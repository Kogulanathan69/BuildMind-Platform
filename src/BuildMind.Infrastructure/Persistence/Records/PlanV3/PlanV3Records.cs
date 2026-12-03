namespace BuildMind.Infrastructure.Persistence.Records.PlanV3;

/// <summary>Immutable authoritative <c>bm-geometry/3.x</c> plan revision (append-only; unique per plan + revision).</summary>
internal sealed class PlanRevisionV3Record
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public int Revision { get; init; }
    public required string IntegrityHash { get; init; }
    public string? ParentIntegrityHash { get; init; }
    public required string GeometryJson { get; init; }
    public required string Source { get; init; }
    public string? ChangeSummary { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public string? RegulationContextJson { get; init; }
}

internal sealed class RefinementProposalV3Record
{
    public Guid Id { get; init; }
    public required string ProposalId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public int BaseRevision { get; init; }
    public required string BaseIntegrityHash { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string RequestText { get; init; }
    public required string Interpreter { get; init; }
    public string? OperationsJson { get; init; }
    public string? ResultIntegrityHash { get; init; }
    public string? RequirementsPatchJson { get; init; }
    public required string State { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public long RowVersion { get; set; }
}

internal sealed class ArtifactJobV3Record
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public int Revision { get; init; }
    public required string GeometryHash { get; init; }
    public required string KindsCsv { get; init; }
    public required string IdempotencyKey { get; init; }
    public required string State { get; set; }
    public int Attempts { get; set; }
    public bool CancelRequested { get; set; }
    public int ArtifactsDone { get; set; }
    public string? FailureCode { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public long Version { get; set; }
}

internal sealed class ArtifactV3Record
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public int Revision { get; init; }
    public required string GeometryHash { get; init; }
    public Guid JobId { get; init; }
    public required string Kind { get; init; }
    public required string FileName { get; init; }
    public required string MediaType { get; init; }
    public long SizeBytes { get; init; }
    public required string Sha256 { get; init; }
    public required string DrawingsVersion { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
}

internal sealed class RequirementsRevisionV3Record
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ProjectId { get; init; }
    public int Revision { get; init; }
    public required string PayloadJson { get; init; }
    public required string PayloadSha256 { get; init; }
    public bool Valid { get; init; }
    public required string ConflictsJson { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

/// <summary>V3 architect review of one exact plan revision (no approval state; see V3ArchitectReviewService).</summary>
internal sealed class ArchitectReviewV3Record
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ArchitectId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public int Revision { get; init; }
    public string IntegrityHash { get; init; } = string.Empty;
    public Guid ArtifactJobId { get; init; }
    public string State { get; set; } = string.Empty;
    public string PolicyVersion { get; init; } = string.Empty;
    public string EntriesJson { get; set; } = "[]";
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; set; }
    public long Version { get; set; }
}

/// <summary>
/// One architectural alternative produced by a V3 generation run, kept so the customer can compare and select
/// after the job finishes (WP07). Append-only: a rerun creates a new job, never rewrites an earlier alternative.
/// </summary>
internal sealed class GenerationAlternativeV3Record
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid JobId { get; init; }
    public Guid PlanId { get; init; }
    public required string AlternativeId { get; init; }
    public required string Strategy { get; init; }
    public required string Footprint { get; init; }
    public int Ordinal { get; init; }
    public required string PayloadJson { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

/// <summary>
/// The bm-generation-result/3 outcome of one V3 generation run (WP08 / BL-18), kept for every run — successful,
/// partial or refused — so the customer can be told the stable reason code and the message meant for them.
/// </summary>
internal sealed class GenerationOutcomeV3Record
{
    public Guid JobId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ProjectId { get; init; }
    public required string ContractVersion { get; init; }
    public required string EngineVersion { get; init; }
    public required string Status { get; init; }
    public string? ReasonCode { get; init; }
    public required string ReasonCategory { get; init; }
    public required string CustomerMessage { get; init; }
    public int FeasibleDistinctConcepts { get; init; }
    public string? EvidenceStatus { get; init; }
    public string? CorrelationId { get; init; }
    public required string PayloadJson { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}
