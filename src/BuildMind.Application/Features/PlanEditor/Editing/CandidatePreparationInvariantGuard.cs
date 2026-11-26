using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.Features.PlanEditor.Editing;

/// <summary>
/// Freezes a persistence-free preview into the existing immutable Candidate Create
/// handoff shape. Passing this guard is not authority to persist: land,
/// requirements, validation freshness, actor/session and plan-head observations
/// still require revalidation inside the protected transaction.
/// </summary>
internal static class CandidatePreparationInvariantGuard
{
    internal static PreparedCandidateSnapshot Freeze(
        CreateCandidatePreviewCommand command,
        Guid authenticatedOwnerId,
        CandidatePreviewSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(candidate);
        if (authenticatedOwnerId == Guid.Empty)
            throw new ArgumentException("A trusted actor is required.", nameof(authenticatedOwnerId));
        if (command.Command is null)
            throw new ArgumentException("A candidate command is required.", nameof(command));
        if (candidate.CandidateId == Guid.Empty ||
            candidate.ProjectId != command.ProjectId ||
            candidate.PlanId != command.PlanId ||
            candidate.OwnerId != authenticatedOwnerId ||
            candidate.BaseRevisionId != command.BaseRevisionId ||
            candidate.CommandId != command.Command.CommandId ||
            candidate.LandRevisionId == Guid.Empty ||
            candidate.RequirementsRevisionId == Guid.Empty ||
            candidate.Status != CandidatePreviewStatus.Pending)
        {
            throw new ArgumentException(
                "Prepared candidate identity does not match the trusted preparation scope.",
                nameof(candidate));
        }

        var geometry = FrozenGeometrySnapshot.Create(
            candidate.GeometrySchemaVersion,
            candidate.GeometryJson,
            candidate.GeometryHash);
        if (geometry.ProjectId != candidate.ProjectId ||
            geometry.PlanId != candidate.PlanId ||
            geometry.LandRevisionId != candidate.LandRevisionId ||
            geometry.RequirementsRevisionId != candidate.RequirementsRevisionId)
        {
            throw new ArgumentException(
                "Prepared candidate geometry does not match its exact revision bindings.",
                nameof(candidate));
        }

        var evidence = candidate.Validation ?? throw new ArgumentException(
            "Prepared candidate validation evidence is required.", nameof(candidate));
        var validation = FrozenValidationEvidence.Create(
            evidence.ValidationId,
            evidence.ValidatorVersion,
            evidence.GeometryHash,
            candidate.LandRevisionId,
            candidate.RequirementsRevisionId,
            evidence.GeometryValid,
            evidence.RequirementsMatch,
            evidence.RegulatoryEvidenceStatus,
            evidence.HasBlockingIssues,
            evidence.ValidatedAtUtc,
            issueCodes: null);

        return PreparedCandidateSnapshot.Create(
            candidate.CandidateId,
            candidate.OwnerId,
            candidate.BaseRevisionId,
            candidate.LandRevisionId,
            candidate.RequirementsRevisionId,
            geometry,
            validation,
            candidate.CreatedAtUtc,
            candidate.ExpiresAtUtc);
    }

}
