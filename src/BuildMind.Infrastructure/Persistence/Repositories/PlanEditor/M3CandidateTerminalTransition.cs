using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal static class M3CandidateTerminalTransition
{
    internal static bool TryApply(
        CandidateApplyMutationRequest request,
        PlanEditCandidateRecord candidate,
        Guid revisionId,
        DateTimeOffset authoritativeUtcNow,
        out M3CandidateApplyPreparation? preparation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);

        if (revisionId == Guid.Empty)
            throw new ArgumentException(
                "Applied revision identity is required.", nameof(revisionId));
        if (revisionId == candidate.BaseRevisionId)
            throw new ArgumentException(
                "Applied revision identity must differ from the base revision.",
                nameof(revisionId));

        if (!M3CandidateApplyPreparationGuard.TryPrepare(
                request,
                candidate,
                authoritativeUtcNow,
                out preparation))
        {
            return false;
        }

        candidate.Status = CandidatePreviewStatus.Applied;
        candidate.AppliedRevisionId = revisionId;
        return true;
    }

    internal static bool TryReject(
        CandidateRejectMutationRequest request,
        PlanEditCandidateRecord candidate,
        DateTimeOffset authoritativeUtcNow)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);

        var state = Evaluate(
            request.Scope,
            request.CandidateId,
            candidate,
            authoritativeUtcNow);

        if (state != M3PersistedCandidateState.Eligible)
            return false;

        candidate.Status = CandidatePreviewStatus.Rejected;
        return true;
    }

    internal static bool TryExpire(
        CandidateExpireMutationRequest request,
        PlanEditCandidateRecord candidate,
        DateTimeOffset authoritativeUtcNow)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);

        var state = Evaluate(
            request.Scope,
            request.CandidateId,
            candidate,
            authoritativeUtcNow);

        if (state != M3PersistedCandidateState.ExpiryReached)
            return false;

        if (candidate.ExpiresAtUtc != request.ExpiresAtUtc)
            return false;

        if (!CandidateExpiryBoundary.CanExpire(
                authoritativeUtcNow,
                candidate.ExpiresAtUtc))
            return false;

        candidate.Status = CandidatePreviewStatus.Expired;
        return true;
    }

    private static M3PersistedCandidateState Evaluate(
        AtomicMutationScope scope,
        Guid candidateId,
        PlanEditCandidateRecord candidate,
        DateTimeOffset authoritativeUtcNow)
    {
        if (candidate.ProjectId != scope.ProjectId ||
            candidate.PlanId != scope.PlanId ||
            candidate.CandidateId != candidateId ||
            candidate.OwnerId != scope.TrustedActorId)
        {
            return M3PersistedCandidateState.BindingMismatch;
        }

        var expectation = new M3PersistedCandidateExpectation(
            scope.ProjectId,
            scope.PlanId,
            candidateId,
            scope.TrustedActorId,
            candidate.BaseRevisionId,
            candidate.LandRevisionId,
            candidate.RequirementsRevisionId,
            candidate.GeometryHash,
            candidate.ValidationId);

        return M3PersistedCandidateGuard.Evaluate(
            candidate,
            expectation,
            authoritativeUtcNow);
    }
}
