using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// Converts a prepared candidate into M4's canonical persistence record.
/// Mapping only: this class does not authorize, transact or persist.
/// </summary>
internal static class M3CandidateRecordMapper
{
    internal static PlanEditCandidateRecord ToPendingRecord(
        CandidateCreateMutationRequest request,
        PreparedCandidateSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);

        var scope = request.Scope;
        var geometry = candidate.Geometry;
        var validation = candidate.Validation;

        // The sealed request's private constructor and validating factory enforce
        // the create-operation invariant. Do not consume provisional operation types here.
        if (candidate.OwnerId != scope.TrustedActorId ||
            candidate.BaseRevisionId != request.ExpectedBaseRevisionId ||
            candidate.LandRevisionId != request.LandRevisionId ||
            candidate.RequirementsRevisionId != request.RequirementsRevisionId ||
            geometry.ProjectId != scope.ProjectId ||
            geometry.PlanId != scope.PlanId ||
            geometry.LandRevisionId != candidate.LandRevisionId ||
            geometry.RequirementsRevisionId != candidate.RequirementsRevisionId ||
            validation.LandRevisionId != candidate.LandRevisionId ||
            validation.RequirementsRevisionId != candidate.RequirementsRevisionId ||
            !string.Equals(geometry.GeometryHash, validation.GeometryHash,
                StringComparison.Ordinal) ||
            !validation.GeometryValid ||
            validation.HasBlockingIssues ||
            candidate.ExpiresAtUtc <= candidate.CreatedAtUtc)
        {
            throw new ArgumentException(
                "Candidate is not bound to the exact authorized mutation intent.",
                nameof(candidate));
        }

        return new PlanEditCandidateRecord
        {
            ProjectId = scope.ProjectId,
            PlanId = scope.PlanId,
            CandidateId = candidate.CandidateId,
            OwnerId = candidate.OwnerId,
            BaseRevisionId = candidate.BaseRevisionId,
            LandRevisionId = candidate.LandRevisionId,
            RequirementsRevisionId = candidate.RequirementsRevisionId,
            CommandId = request.Command.CommandId,

            GeometryJson = geometry.ExactJson,
            GeometryHash = geometry.GeometryHash,
            GeometrySchemaVersion = geometry.SchemaVersion,

            ValidationId = validation.ValidationId,
            ValidatorVersion = validation.ValidatorVersion,
            ValidationGeometryHash = validation.GeometryHash,
            GeometryValid = validation.GeometryValid,
            RequirementsMatch = validation.RequirementsMatch,
            RegulatoryEvidenceStatus = validation.RegulatoryEvidenceStatus,
            HasBlockingIssues = validation.HasBlockingIssues,
            ValidationIssueCodesJson = JsonSerializer.Serialize(validation.IssueCodes),
            ValidatedAtUtc = validation.ValidatedAtUtc,

            CreatedAtUtc = candidate.CreatedAtUtc,
            ExpiresAtUtc = candidate.ExpiresAtUtc,
            Status = CandidatePreviewStatus.Pending,
            AppliedRevisionId = null
        };
    }
}
