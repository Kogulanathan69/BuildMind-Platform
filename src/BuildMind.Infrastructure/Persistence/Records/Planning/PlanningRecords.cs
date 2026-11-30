namespace BuildMind.Infrastructure.Persistence.Records.Planning;

internal sealed class GenerationJobRecord
{
    public const int KeyMaxLength = 64;
    public const int CodeMaxLength = 80;
    public const int LabelMaxLength = 64;

    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public Guid RequestedBy { get; init; }
    public required string IdempotencyKey { get; init; }
    public Guid LandRevisionId { get; init; }
    public Guid RequirementsRevisionId { get; init; }
    public required string Status { get; set; }
    public string? Outcome { get; set; }
    public string? ReasonCode { get; set; }
    public string? AlgorithmVersion { get; set; }
    public required string EvidenceMode { get; init; }
    public int Seed { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public required string DiagnosticsJson { get; set; }
    public string? EvidencePackId { get; init; }
    public string? QueuedWorkJson { get; set; }
    public string? ClaimedByInstance { get; set; }
    public DateTimeOffset? ClaimedAtUtc { get; set; }
}

internal sealed class GenerationCandidateRecord
{
    public Guid Id { get; init; }
    public Guid JobId { get; init; }
    public Guid ProjectId { get; init; }
    public int Ordinal { get; init; }
    public required string GeometryJson { get; init; }
    public required string GeometryHash { get; init; }
    public required string MetricsJson { get; init; }
    public required string ValidationJson { get; init; }
    public required string DiversitySignature { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>M3 edit candidate (pending until applied, rejected or expired).</summary>
internal sealed class PlanEditCandidateRecord
{
    public Guid CandidateId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid BaseRevisionId { get; init; }
    public Guid LandRevisionId { get; init; }
    public Guid RequirementsRevisionId { get; init; }
    public Guid CommandId { get; init; }
    public required string GeometryJson { get; init; }
    public required string GeometryHash { get; init; }
    public required string GeometrySchemaVersion { get; init; }
    public Guid ValidationId { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public required string Status { get; set; }
}

/// <summary>Immutable final confirmation of an exact plan revision (one per plan).</summary>
internal sealed class PlanConfirmationRecord
{
    public Guid ConfirmationId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public Guid ConfirmedRevisionId { get; init; }
    public required string GeometryHash { get; init; }
    public Guid ValidationId { get; init; }
    public Guid ConfirmedBy { get; init; }
    public DateTimeOffset ConfirmedAtUtc { get; init; }
    public bool WarningAcknowledgement { get; init; }
}

/// <summary>Server-issued plan validation evidence ledger; plan revisions may cite only these rows.</summary>
internal sealed class PlanValidationEvidenceRecord
{
    public Guid ValidationId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public required string ValidatorVersion { get; init; }
    public required string GeometryHash { get; init; }
    public bool GeometryValid { get; init; }
    public bool? RequirementsMatch { get; init; }
    public required string RegulatoryEvidenceStatus { get; init; }
    public bool HasBlockingIssues { get; init; }
    public DateTimeOffset ValidatedAtUtc { get; init; }
    public required string DiagnosticsJson { get; init; }
}

/// <summary>A customer-reviewed boundary role for one physical edge of one exact land revision (never inferred).</summary>
internal sealed class LandEdgeRoleRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid LandRevisionId { get; set; }
    public Guid EdgeId { get; set; }
    public required string Role { get; set; }
    public required string EvidenceSource { get; set; }
    public string? EvidenceNote { get; set; }
    public Guid ReviewedBy { get; set; }
    public DateTimeOffset ReviewedAtUtc { get; set; }
}
