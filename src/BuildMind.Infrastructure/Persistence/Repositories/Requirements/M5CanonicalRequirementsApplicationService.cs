using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.Transactions;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

// Canonical requirements HTTP application adapter. No route is enabled by this class.
// A server-generated operation is scoped to one call; this does not promise client retry idempotency.
internal sealed class M5CanonicalRequirementsApplicationService(BuildMindDbContext context,
    TransactionRunner transactions, ICurrentUser user, IRequirementCatalogueProvider catalogues,
    IM5C01AuthoritativeAtomicPort writer, TimeProvider clock)
    : IRequirementsApplicationService, IRequirementsSectionApplicationService
{
    private readonly M5CanonicalWorkflowBoundary boundary = new(context, transactions, user);
    private sealed record AuthorizedRead(ProjectAuthorizationSnapshot Scope, RequirementRevisionDto? Current);
    private bool Authenticated => user.IsAuthenticated && user.UserId is { } actor && actor != Guid.Empty && user.SessionVersion is > 0;

    private Task<AuthorizedRead?> Read(Guid project, CancellationToken ct) =>
        boundary.RunAsync<AuthorizedRead?>(project, null, async (scope, token) =>
        {
            var result = await new M5CanonicalRequirementsReader(context, user).GetCurrentAsync(scope, token);
            return result.Status switch
            {
                M5ApplicableRequirementsStatus.Current when result.Snapshot is not null => new AuthorizedRead(scope, new RequirementRevisionDto(result.Snapshot)),
                M5ApplicableRequirementsStatus.Missing => new AuthorizedRead(scope, null),
                M5ApplicableRequirementsStatus.Denied => null,
                _ => throw new InvalidDataException("Inconsistent current requirements observation.")
            };
        }, ct);

    public async Task<RequirementsOperationResult> GetAsync(Guid projectId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Authenticated) return new(RequirementsOperationStatus.Unauthenticated);
        var read = await Read(projectId, ct);
        return read is null ? new(RequirementsOperationStatus.NotFound) : read.Current is null
            ? new(RequirementsOperationStatus.NoSavedRevision) : new(RequirementsOperationStatus.Success, read.Current);
    }
    public Task<RequirementsOperationResult> SaveAsync(Guid projectId, SaveRequirementsRequest? request, CancellationToken ct) =>
        Save(projectId, _ => request, false, ct);
    public Task<RequirementsOperationResult> SaveDesignMethodAsync(Guid projectId, SaveDesignMethodRequest request, CancellationToken ct) =>
        Save(projectId, current => M5C01IsolatedSectionComposer.DesignMethod(current!, request), true, ct);
    public Task<RequirementsOperationResult> SaveSpacesAsync(Guid projectId, SaveAdditionalSpacesRequest request, CancellationToken ct) =>
        Save(projectId, current => M5C01IsolatedSectionComposer.Spaces(current!, request), true, ct);
    public Task<RequirementsOperationResult> SaveRelationshipsAsync(Guid projectId, SaveRoomRelationshipsRequest request, CancellationToken ct) =>
        Save(projectId, current => M5C01IsolatedSectionComposer.Relationships(current!, request), true, ct);

    private async Task<RequirementsOperationResult> Save(Guid project, Func<RequirementRevisionDto?, SaveRequirementsRequest?> compose,
        bool section, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Authenticated) return new(RequirementsOperationStatus.Unauthenticated);
        var read = await Read(project, ct);
        if (read is null) return new(RequirementsOperationStatus.NotFound);
        if (section && read.Current is null) return new(RequirementsOperationStatus.RevisionConflict);
        SaveRequirementsRequest? request;
        try { request = compose(read.Current); }
        catch (M5C01StaleSectionException) { return new(RequirementsOperationStatus.RevisionConflict); }
        var catalogue = await catalogues.GetForProjectAsync(project, ct);
        var validation = RequirementContractValidator.Validate(request, catalogue);
        if (validation.Status == RequirementValidationStatus.PolicyUnavailable) return new(RequirementsOperationStatus.DependencyUnavailable);
        var conflicts = validation.Issues.Where(x => x.Code == "CATALOGUE_VERSION_MISMATCH").ToArray();
        if (conflicts.Length != 0) return new(RequirementsOperationStatus.CatalogueConflict, issues: conflicts);
        if (validation.Status != RequirementValidationStatus.Valid) return new(RequirementsOperationStatus.ValidationFailed, issues: validation.Issues);
        if (request!.ExpectedRevisionId != read.Current?.RevisionId) return new(RequirementsOperationStatus.RevisionConflict);
        var revision = validation.CreateRevision(Guid.NewGuid(), project, checked((read.Current?.RevisionNumber ?? 0L) + 1),
            M5CanonicalWorkflowBoundary.Microseconds(clock.GetUtcNow()));
        // Authorization and head CAS are rechecked in the writer transaction. Never rebase or retry an uncertain commit.
        var command = new M5C01PreparedCommand(read.Scope, Guid.NewGuid(), request.ExpectedRevisionId, revision);
        var result = await writer.ExecuteAuthorizedOnceAsync(command, ct);
        return result.Kind switch
        {
            M5C01OutcomeKind.Saved or M5C01OutcomeKind.ConfirmedReplay when result.SavedRevisionId == revision.Id =>
                new(RequirementsOperationStatus.Success, new RequirementRevisionDto(revision)),
            M5C01OutcomeKind.AccessDenied or M5C01OutcomeKind.AuthorizationChanged or M5C01OutcomeKind.ProjectNotFound => new(RequirementsOperationStatus.NotFound),
            M5C01OutcomeKind.RequirementRevisionConflict => new(RequirementsOperationStatus.RevisionConflict),
            M5C01OutcomeKind.DependencyTimeout => new(RequirementsOperationStatus.DependencyTimeout),
            M5C01OutcomeKind.DependencyUnavailable => new(RequirementsOperationStatus.DependencyUnavailable),
            _ => new(RequirementsOperationStatus.InvalidDependencyResponse)
        };
    }
}
