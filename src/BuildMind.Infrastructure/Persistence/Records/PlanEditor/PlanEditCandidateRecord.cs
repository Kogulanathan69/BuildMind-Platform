using BuildMind.Application.Features.PlanEditor.Editing;

namespace BuildMind.Infrastructure.Persistence.Records.PlanEditor;

internal sealed class PlanEditCandidateRecord
{
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public Guid CandidateId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid BaseRevisionId { get; init; }
    public Guid LandRevisionId { get; init; }
    public Guid RequirementsRevisionId { get; init; }
    public Guid CommandId { get; init; }

    public required string GeometryJson { get; init; }
    public required string GeometryHash { get; init; }
    public required string GeometrySchemaVersion { get; init; }

    public Guid ValidationId { get; init; }
    public required string ValidatorVersion { get; init; }
    public required string ValidationGeometryHash { get; init; }
    public bool GeometryValid { get; init; }
    public bool? RequirementsMatch { get; init; }
    public required string RegulatoryEvidenceStatus { get; init; }
    public bool HasBlockingIssues { get; init; }
    public required string ValidationIssueCodesJson { get; init; }
    public DateTimeOffset ValidatedAtUtc { get; init; }

    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public CandidatePreviewStatus Status { get; set; }

    public Guid? AppliedRevisionId { get; set; }
}
