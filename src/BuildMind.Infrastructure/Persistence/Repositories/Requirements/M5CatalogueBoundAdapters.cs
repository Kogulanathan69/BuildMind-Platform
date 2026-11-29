using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.Transactions;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

// Catalogue is an immutable startup snapshot; no client-selected catalogue and no external I/O in the mutation transaction.
internal sealed class M5CatalogueBoundAtomicPort(M5CanonicalAtomicRequirementsWriter writer,
    M5ApprovedCatalogueProvider catalogues) : IM5C01AuthoritativeAtomicPort
{
    public async Task<M5C01Outcome> ExecuteAuthorizedOnceAsync(M5C01PreparedCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        token.ThrowIfCancellationRequested();
        var r = command.Revision;
        var catalogue = await catalogues.GetForProjectAsync(r.ProjectId, token);
        if (catalogue is null) return new(M5C01OutcomeKind.DependencyUnavailable);
        var dto = new RequirementRevisionDto(r);
        var request = new SaveRequirementsRequest(command.ExpectedRevisionId, dto.CatalogueVersion, dto.FloorCount,
            dto.GroundFloorRooms, dto.AdditionalSpaces, dto.Relationships, dto.DesignMethod);
        if (r.SchemaVersion != catalogue.SchemaVersion || RequirementContractValidator.Validate(request, catalogue).Status != RequirementValidationStatus.Valid)
            return new(M5C01OutcomeKind.IntegrityFailure);
        return await writer.ExecuteAuthorizedOnceAsync(command, token);
    }

    // Reconciliation remains read-only, with the original persisted fingerprint and fresh session authorization.
    public Task<M5C01Outcome> ReconcileAuthorizedReadOnlyAsync(Guid projectId, Guid operationId, string fingerprint, CancellationToken token) =>
        writer.ReconcileAuthorizedReadOnlyAsync(projectId, operationId, fingerprint, token);
}

internal sealed class M5CatalogueBoundRequirementsAuthority(M5CanonicalRequirementsAuthority authority,
    M5ApprovedCatalogueProvider catalogues) : IM5JointRequirementsAuthorityCandidate
{
    public async Task<M5AuthorityObservation?> ReadAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope,
        M5AuthorityRequest request, CancellationToken cancellationToken)
    {
        var observation = await authority.ReadAsync(context, scope, request, cancellationToken);
        if (observation is null || observation.CatalogueIdentity != request.CatalogueIdentity ||
            !catalogues.Matches(scope.ProjectId, request.CatalogueIdentity, request.CatalogueVersion, observation.ReadinessContext?.Catalogue)) return null;
        return observation;
    }
}

// Independent authorized current read. The durable writer repeats authorization and revision CAS.
internal sealed class M5CanonicalSnapshotReadPort(BuildMindDbContext context, TransactionRunner transactions,
    ICurrentUser user) : IM5C01AuthorizedSnapshotReadPort
{
    private readonly M5CanonicalWorkflowBoundary boundary = new(context, transactions, user);
    public Task<RequirementRevisionDto?> ReadAuthorizedAsync(Guid projectId, CancellationToken token) =>
        boundary.RunAsync<RequirementRevisionDto?>(projectId, null, async (scope, ct) =>
        {
            var result = await new M5CanonicalRequirementsReader(context, user).GetCurrentAsync(scope, ct);
            return result.Status == M5ApplicableRequirementsStatus.Current && result.Snapshot is { } revision
                ? new RequirementRevisionDto(revision) : null;
        }, token);
}

internal sealed class M5CatalogueRevisionPreparation(M5ApprovedCatalogueProvider catalogues, TimeProvider clock)
    : IM5C01ValidatedRevisionPreparationPort
{
    public async Task<RequirementRevision> PrepareValidatedAsync(Guid projectId, SaveRequirementsRequest request,
        long nextRevisionNumber, CancellationToken token)
    {
        var catalogue = await catalogues.GetForProjectAsync(projectId, token);
        var validation = RequirementContractValidator.Validate(request, catalogue);
        if (validation.Status != RequirementValidationStatus.Valid)
            throw new InvalidOperationException("Approved requirements validation did not succeed.");
        var utc = clock.GetUtcNow();
        var time = new DateTimeOffset(utc.UtcTicks - utc.UtcTicks % 10, TimeSpan.Zero);
        return validation.CreateRevision(Guid.NewGuid(), projectId, nextRevisionNumber, time);
    }
}
