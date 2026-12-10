using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// Exact apply material reconstructed from the locked persisted candidate.
/// The source candidate identity is retained independently of the future
/// revision identity so an atomic caller cannot substitute request material.
/// </summary>
internal sealed record M3CandidateApplyPreparation(
    Guid SourceCandidateId,
    Guid EditCommandId,
    PreparedRevisionSnapshot Revision);

internal static class M3CandidateApplyPreparationGuard
{
    internal static bool TryPrepare(
        CandidateApplyMutationRequest request,
        PlanEditCandidateRecord candidate,
        DateTimeOffset authoritativeUtcNow,
        out M3CandidateApplyPreparation? preparation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);

        var expected = new M3PersistedCandidateExpectation(
            request.Scope.ProjectId,
            request.Scope.PlanId,
            request.CandidateId,
            request.Scope.TrustedActorId,
            request.ExpectedBaseRevisionId,
            request.LandRevisionId,
            request.RequirementsRevisionId,
            request.CandidateGeometryHash,
            request.ValidationEvidenceId);

        if (M3PersistedCandidateGuard.Evaluate(
                candidate, expected, authoritativeUtcNow) !=
            M3PersistedCandidateState.Eligible)
        {
            preparation = null;
            return false;
        }

        var persisted = M3CandidateRevisionMapper.ToPreparedRevision(candidate);
        if (!ExactlyMatches(request.PreparedRevision, persisted))
        {
            preparation = null;
            return false;
        }

        preparation = new M3CandidateApplyPreparation(
            candidate.CandidateId,
            candidate.CommandId,
            persisted);
        return true;
    }

    private static bool ExactlyMatches(
        PreparedRevisionSnapshot requested,
        PreparedRevisionSnapshot persisted)
    {
        var requestedGeometry = requested.Geometry;
        var persistedGeometry = persisted.Geometry;
        var requestedValidation = requested.Validation;
        var persistedValidation = persisted.Validation;

        return requested.ExpectedBaseRevisionId == persisted.ExpectedBaseRevisionId &&
            requested.LandRevisionId == persisted.LandRevisionId &&
            requested.RequirementsRevisionId == persisted.RequirementsRevisionId &&
            string.Equals(requestedGeometry.SchemaVersion,
                persistedGeometry.SchemaVersion, StringComparison.Ordinal) &&
            string.Equals(requestedGeometry.ExactJson,
                persistedGeometry.ExactJson, StringComparison.Ordinal) &&
            string.Equals(requestedGeometry.GeometryHash,
                persistedGeometry.GeometryHash, StringComparison.Ordinal) &&
            requestedGeometry.ProjectId == persistedGeometry.ProjectId &&
            requestedGeometry.PlanId == persistedGeometry.PlanId &&
            requestedGeometry.LandRevisionId == persistedGeometry.LandRevisionId &&
            requestedGeometry.RequirementsRevisionId ==
                persistedGeometry.RequirementsRevisionId &&
            requestedValidation.ValidationId == persistedValidation.ValidationId &&
            string.Equals(requestedValidation.ValidatorVersion,
                persistedValidation.ValidatorVersion, StringComparison.Ordinal) &&
            string.Equals(requestedValidation.GeometryHash,
                persistedValidation.GeometryHash, StringComparison.Ordinal) &&
            requestedValidation.LandRevisionId == persistedValidation.LandRevisionId &&
            requestedValidation.RequirementsRevisionId ==
                persistedValidation.RequirementsRevisionId &&
            requestedValidation.GeometryValid == persistedValidation.GeometryValid &&
            requestedValidation.RequirementsMatch == persistedValidation.RequirementsMatch &&
            string.Equals(requestedValidation.RegulatoryEvidenceStatus,
                persistedValidation.RegulatoryEvidenceStatus, StringComparison.Ordinal) &&
            requestedValidation.HasBlockingIssues == persistedValidation.HasBlockingIssues &&
            requestedValidation.ValidatedAtUtc == persistedValidation.ValidatedAtUtc &&
            requestedValidation.IssueCodes.SequenceEqual(
                persistedValidation.IssueCodes, StringComparer.Ordinal);
    }
}
