using System.Text.Json;
using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;

namespace BuildMind.Infrastructure.Integration;

/// <summary>
/// Fail-closed D05 coordination of M5 readiness, M2 exact confirmed land and the
/// canonical M2/M5/M7 materialization + revision verifier boundaries. This bridge
/// deliberately has NO production DI registration: no authoritative materializer,
/// verifier, atomic M4 commit or approved geometry/evidence mapping exists yet.
/// </summary>
public sealed class M6GenerationTrustedInputContextBridge : IGenerationInputContextPort
{
    private readonly IRequirementReadinessSource _readiness;
    private readonly IConfirmedLandRevisionPort _land;
    private readonly IGenerationCanonicalInputMaterializer _materializer;
    private readonly IGenerationCanonicalRevisionVerifier _revisions;

    public M6GenerationTrustedInputContextBridge(
        IRequirementReadinessSource readiness,
        IConfirmedLandRevisionPort land,
        IGenerationCanonicalInputMaterializer materializer,
        IGenerationCanonicalRevisionVerifier revisions)
    {
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _land = land ?? throw new ArgumentNullException(nameof(land));
        _materializer = materializer ?? throw new ArgumentNullException(nameof(materializer));
        _revisions = revisions ?? throw new ArgumentNullException(nameof(revisions));
    }

    public async Task<GenerationInputResolution> ResolveAsync(
        GenerationAuthorizationSnapshot authorization,
        Guid? expectedLandRevisionId,
        Guid? expectedRequirementsRevisionId,
        int seed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidAuthority(authorization))
            return new(GenerationInputResolutionStatus.Unauthorized);
        if (seed < 0 || expectedLandRevisionId == Guid.Empty || expectedRequirementsRevisionId == Guid.Empty)
            return Unavailable(RegisteredJobDiagnosticCodes.GenerationUnavailable);

        var result = await _readiness.GetAsync(authorization.ProjectId, authorization.ActorId, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is null)
            return Unavailable(RegisteredJobDiagnosticCodes.GenerationUnavailable);
        if (result.Status == RequirementReadinessStatus.Incomplete)
            return new(GenerationInputResolutionStatus.Incomplete,
                DiagnosticCodes: [RegisteredJobDiagnosticCodes.GenerationUnavailable]);
        if (result.Status != RequirementReadinessStatus.Ready || result.Snapshot is null)
            return Unavailable(RegisteredJobDiagnosticCodes.GenerationUnavailable);

        var snapshot = result.Snapshot;
        if (snapshot.ProjectId != authorization.ProjectId ||
            snapshot.LandRevisionId == Guid.Empty || snapshot.RequirementsRevisionId == Guid.Empty ||
            snapshot.Requirements.ProjectId != authorization.ProjectId)
            return Unavailable(RegisteredJobDiagnosticCodes.GenerationUnavailable);
        if (expectedLandRevisionId is { } expectedLand && expectedLand != snapshot.LandRevisionId ||
            expectedRequirementsRevisionId is { } expectedReq && expectedReq != snapshot.RequirementsRevisionId)
            return new(GenerationInputResolutionStatus.StaleRevision,
                DiagnosticCodes: [RegisteredJobDiagnosticCodes.InputRevisionMismatch]);

        var confirmed = await _land.GetAsync(authorization.ProjectId, snapshot.LandRevisionId, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (confirmed is null || confirmed.ProjectId != authorization.ProjectId ||
            confirmed.RevisionId != snapshot.LandRevisionId ||
            string.IsNullOrWhiteSpace(confirmed.GeometrySchemaVersion) ||
            confirmed.BoundaryGeometry.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            return Unavailable(RegisteredJobDiagnosticCodes.ValidationUnavailable);

        if (!await _revisions.AreCurrentAsync(
                authorization, snapshot.LandRevisionId, snapshot.RequirementsRevisionId, cancellationToken)
                .ConfigureAwait(false))
            return new(GenerationInputResolutionStatus.StaleRevision,
                DiagnosticCodes: [RegisteredJobDiagnosticCodes.InputRevisionMismatch]);

        var input = await _materializer.MaterializeVerifiedAsync(
                authorization, snapshot, confirmed, seed, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (input is null || input.ProjectId != authorization.ProjectId ||
            input.LandRevisionId != snapshot.LandRevisionId ||
            input.RequirementsRevisionId != snapshot.RequirementsRevisionId || input.Seed != seed)
            return Unavailable(RegisteredJobDiagnosticCodes.GenerationUnavailable);

        try
        {
            GenerationContractValidation.Validate(input);
        }
        catch (GenerationContractException)
        {
            return Unavailable(RegisteredJobDiagnosticCodes.GenerationUnavailable);
        }

        // A self-declared REVIEWED string is NOT trusted provenance. The injected
        // materializer is contractually required to perform authoritative M7 checks.
        // This structural gate is an additional defense, not an independent review.
        if (input.RegulatoryEvidence.Status != RegulatoryEvidenceStatuses.Reviewed)
            return new(GenerationInputResolutionStatus.Incomplete,
                DiagnosticCodes: [RegisteredJobDiagnosticCodes.ValidationUnavailable]);

        return new(GenerationInputResolutionStatus.Ready, input);
    }

    public Task<bool> AreRevisionsCurrentAsync(
        GenerationAuthorizationSnapshot authorization,
        Guid landRevisionId,
        Guid requirementsRevisionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidAuthority(authorization) || landRevisionId == Guid.Empty || requirementsRevisionId == Guid.Empty)
            return Task.FromResult(false);
        return _revisions.AreCurrentAsync(authorization, landRevisionId, requirementsRevisionId, cancellationToken);
    }

    private static bool ValidAuthority(GenerationAuthorizationSnapshot? authority) =>
        authority is not null && authority.ProjectId != Guid.Empty && authority.ActorId != Guid.Empty &&
        authority.AuthorizationVersion > 0;

    private static GenerationInputResolution Unavailable(string code) =>
        new(GenerationInputResolutionStatus.Unavailable, DiagnosticCodes: [code]);
}
