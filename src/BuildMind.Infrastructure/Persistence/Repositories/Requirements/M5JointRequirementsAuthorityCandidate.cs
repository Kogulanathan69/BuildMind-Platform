using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Application.Features.Requirements.Services;
using BuildMind.Infrastructure.Persistence;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

internal enum M5ConsumingOperation
{
    CandidateCreate,
    CandidateApply,
    AiEditProposal,
    FinalPlanConfirmation
}

internal sealed record M5AuthorityRequest(
    Guid OperationId,
    M5ConsumingOperation Operation,
    Guid RequirementsRevisionId,
    Guid PlanId,
    Guid CandidateId,
    Guid LandRevisionId,
    string CatalogueIdentity,
    string CatalogueVersion,
    string GeometrySha256);

/// <summary>
/// A confirmation observation from an authorized workflow.
/// Creating this record does not certify that confirmation occurred.
/// </summary>
internal sealed record M5ConfirmationObservation(
    Guid ConfirmationId,
    Guid ProjectId,
    Guid RequirementsRevisionId,
    long RequirementsRevisionNumber,
    string SnapshotSha256,
    DateTimeOffset ConfirmedAtUtc);

/// <summary>
/// Must originate from an approved validation authority.
/// These fields alone do not establish trust.
/// </summary>
internal sealed record M5TrustedValidationObservation(
    Guid ValidationId,
    string ValidatorIdentity,
    string ValidatorSource,
    string ValidatorVersion,
    Guid OperationId,
    M5ConsumingOperation Operation,
    Guid LandRevisionId,
    Guid? ConfirmationId,
    RequirementReadinessStatus ReadinessStatus,
    M5RequirementsEvidenceBindingCandidate Binding,
    bool Passed,
    DateTimeOffset ValidatedAtUtc);

internal enum M5ConfirmationRequirement
{
    Unspecified,
    Required,
    NotRequired
}

/// <summary>
/// Explicit decision from the trusted workflow authority, not a caller flag.
/// This candidate does not define or approve any actual workflow policy.
/// </summary>
internal sealed record M5ConfirmationPolicyObservation(
    Guid OperationId,
    M5ConsumingOperation Operation,
    Guid RequirementsRevisionId,
    string PolicyVersion,
    M5ConfirmationRequirement Requirement);

internal sealed record M5AuthorityObservation(
    long AuthorizationVersion,
    string CatalogueIdentity,
    RequirementReadinessContext? ReadinessContext,
    M5ConfirmationObservation? Confirmation,
    M5TrustedValidationObservation? Validation,
    M5ConfirmationPolicyObservation? ConfirmationPolicy = null);

/// <summary>
/// Candidate port for approved M5/M6 authorities.
///
/// Implementations must read authorized current persisted workflow
/// state in the caller's transaction, respect M4 lock ordering,
/// and verify provider identity, approval, freshness and revocation.
///
/// Return null when authority is unavailable.
/// Do not construct observations from untrusted request payloads.
///
/// No production provider or DI registration is supplied.
/// </summary>
internal interface IM5JointRequirementsAuthorityCandidate
{
    Task<M5AuthorityObservation?> ReadAsync(
        BuildMindDbContext context,
        ProjectAuthorizationSnapshot scope,
        M5AuthorityRequest request,
        CancellationToken cancellationToken);
}

internal enum M5JointAuthorityStatus
{
    Denied,
    Missing,
    Stale,
    AuthorityUnavailable,
    AuthorityMismatch,
    ConfirmationRequired,
    ConfirmationMismatch,
    ReadinessRejected,
    ValidationRequired,
    ValidationRejected,
    BindingMismatch,
    AuthorityChecksMatch
}

internal sealed record M5JointAuthorityResult(
    M5JointAuthorityStatus Status,
    RequirementReadinessSnapshot? Snapshot = null,
    Guid? ConfirmationId = null,
    Guid? ValidationId = null);

/// <summary>
/// Isolated transaction-scoped confirmation, readiness and evidence
/// gate. Success is not mutation authorization or final confirmation.
///
/// Trusted actor/session, operation eligibility, lock ordering,
/// provider implementation and the consuming M3 mutation remain
/// separate integration responsibilities.
/// </summary>
internal sealed class M5JointRequirementsAuthorityCandidate(
    BuildMindDbContext context,
    IM5JointRequirementsAuthorityCandidate authority,
    TimeProvider clock)
{
    internal async Task<M5JointAuthorityResult> VerifyAsync(
        ProjectAuthorizationSnapshot scope,
        M5AuthorityRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(clock);

        if (request.OperationId == Guid.Empty ||
            request.LandRevisionId == Guid.Empty ||
            !Enum.IsDefined(request.Operation))
        {
            throw new ArgumentException(
                "Exact consuming operation and land identity required.");
        }

        var transaction = context.Database.CurrentTransaction;

        var current =
            await new M5ApplicableRequirementsCandidate(context)
                .VerifyAsync(
                    scope,
                    request.RequirementsRevisionId,
                    cancellationToken);

        switch (current.Status)
        {
            case M5ApplicableRequirementsStatus.Denied:
                return new(M5JointAuthorityStatus.Denied);

            case M5ApplicableRequirementsStatus.Missing:
                return new(M5JointAuthorityStatus.Missing);

            case M5ApplicableRequirementsStatus.Stale:
                return new(M5JointAuthorityStatus.Stale);

            case M5ApplicableRequirementsStatus.Current:
                break;

            default:
                throw new InvalidDataException(
                    "Unexpected requirements status.");
        }

        var snapshot = current.Snapshot
            ?? throw new InvalidDataException(
                "Applicable snapshot missing.");

        var expected = M5RequirementsEvidenceBinding.Capture(
            snapshot,
            scope.ProjectId,
            request.PlanId,
            request.CandidateId,
            scope.Version.Value,
            request.CatalogueIdentity,
            request.CatalogueVersion,
            request.GeometrySha256);

        cancellationToken.ThrowIfCancellationRequested();

        var observation = await authority.ReadAsync(
            context, scope, request, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (transaction is null ||
            !ReferenceEquals(
                transaction,
                context.Database.CurrentTransaction))
        {
            throw new InvalidOperationException(
                "Authority changed the caller-owned transaction.");
        }

        if (observation is null)
            return new(M5JointAuthorityStatus.AuthorityUnavailable);

        if (observation.AuthorizationVersion != scope.Version.Value ||
            observation.CatalogueIdentity != request.CatalogueIdentity)
            return new(M5JointAuthorityStatus.AuthorityMismatch);

        // Unknown policy is fail-closed. Only a trusted authority may supply
        // an applicable policy observation. A policy version string is a
        // binding field, not proof of approval or persisted provenance.
        var policy = observation.ConfirmationPolicy;
        if (policy is null ||
            policy.Requirement == M5ConfirmationRequirement.Unspecified)
            return new(M5JointAuthorityStatus.AuthorityUnavailable);

        if (!Enum.IsDefined(policy.Requirement) ||
            policy.OperationId != request.OperationId ||
            policy.Operation != request.Operation ||
            policy.RequirementsRevisionId != snapshot.Id ||
            string.IsNullOrWhiteSpace(policy.PolicyVersion) ||
            (request.Operation == M5ConsumingOperation.FinalPlanConfirmation &&
             policy.Requirement != M5ConfirmationRequirement.Required))
            return new(M5JointAuthorityStatus.AuthorityMismatch);

        var confirmation = observation.Confirmation;
        if (confirmation is null &&
            policy.Requirement == M5ConfirmationRequirement.Required)
            return new(M5JointAuthorityStatus.ConfirmationRequired);

        var now = clock.GetUtcNow();

        // Even optional confirmation must match if supplied. Never accept a
        // stale or cross-project confirmation merely because it is optional.
        if (confirmation is not null &&
            (confirmation.ConfirmationId == Guid.Empty ||
             confirmation.ProjectId != scope.ProjectId ||
             confirmation.RequirementsRevisionId != snapshot.Id ||
             confirmation.RequirementsRevisionNumber != snapshot.RevisionNumber ||
             confirmation.SnapshotSha256 != expected.SnapshotSha256 ||
             confirmation.ConfirmedAtUtc.Offset != TimeSpan.Zero ||
             confirmation.ConfirmedAtUtc < snapshot.CreatedAtUtc ||
             confirmation.ConfirmedAtUtc > now))
        {
            return new(M5JointAuthorityStatus.ConfirmationMismatch);
        }

        var readinessContext = observation.ReadinessContext;

        if (readinessContext?.CurrentRequirements is null ||
            readinessContext.ConfirmedLandRevisionId !=
                request.LandRevisionId ||
            M5RequirementsEvidenceBinding.ComputeSnapshotDigest(
                readinessContext.CurrentRequirements) !=
                expected.SnapshotSha256)
        {
            return new(M5JointAuthorityStatus.ReadinessRejected);
        }

        // Reuse the existing requirements catalogue evaluator.
        var readiness = await new RequirementReadinessService(
            new ObservedContext(readinessContext), clock)
            .GetAsync(
                scope.ProjectId,
                scope.ActorId,
                cancellationToken);

        if (readiness.Status != RequirementReadinessStatus.Ready ||
            readiness.Snapshot is null ||
            readiness.Snapshot.RequirementsRevisionId != snapshot.Id ||
            readiness.Snapshot.LandRevisionId != request.LandRevisionId ||
            M5RequirementsEvidenceBinding.ComputeSnapshotDigest(
                readiness.Snapshot.Requirements) !=
                expected.SnapshotSha256)
        {
            return new(M5JointAuthorityStatus.ReadinessRejected);
        }

        var validation = observation.Validation;

        if (validation is null)
            return new(M5JointAuthorityStatus.ValidationRequired);

        if (!validation.Passed ||
            validation.ValidationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(validation.ValidatorIdentity) ||
            string.IsNullOrWhiteSpace(validation.ValidatorSource) ||
            string.IsNullOrWhiteSpace(validation.ValidatorVersion) ||
            validation.OperationId != request.OperationId ||
            validation.Operation != request.Operation ||
            validation.LandRevisionId != request.LandRevisionId ||
            validation.ConfirmationId != confirmation?.ConfirmationId ||
            validation.ReadinessStatus != RequirementReadinessStatus.Ready ||
            validation.ValidatedAtUtc.Offset != TimeSpan.Zero ||
            validation.ValidatedAtUtc < snapshot.CreatedAtUtc ||
            validation.ValidatedAtUtc > now)
        {
            return new(M5JointAuthorityStatus.ValidationRejected);
        }

        if (!M5RequirementsEvidenceBinding.MatchesInputs(
                expected, validation.Binding))
        {
            return new(M5JointAuthorityStatus.BindingMismatch);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Return only the exact persisted requirements snapshot.
        // Final plan confirmation and report eligibility are separate.
        return new(
            M5JointAuthorityStatus.AuthorityChecksMatch,
            new RequirementReadinessSnapshot(
                scope.ProjectId,
                request.LandRevisionId,
                snapshot,
                readiness.Snapshot.CapturedAtUtc),
            confirmation?.ConfirmationId,
            validation.ValidationId);
    }

    private sealed class ObservedContext(
        RequirementReadinessContext value)
        : IRequirementReadinessContextProvider
    {
        public Task<RequirementReadinessContext?> GetAsync(
            Guid projectId,
            Guid authenticatedUserId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<RequirementReadinessContext?>(value);
        }
    }
}