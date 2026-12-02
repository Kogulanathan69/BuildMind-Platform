namespace BuildMind.Infrastructure.Persistence.Records.RegulationV3;

/// <summary>
/// An approved <c>bm-rule/3.0</c> rule version. The payload is immutable once stored (identity = rule id + version,
/// integrity = SHA-256 of the exact UTF-8 payload). Only the publication state changes, and every change is audited in
/// <see cref="RegulationRulePublicationEventRecord"/>.
/// </summary>
internal sealed class RegulationRuleVersionRecord
{
    public Guid Id { get; init; }
    public required string RuleId { get; init; }
    public int Version { get; init; }
    public required string Category { get; init; }
    public required string PayloadJson { get; init; }
    public required string PayloadSha256 { get; init; }
    public bool Synthetic { get; init; }
    public required string Publication { get; set; }
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public required string ReviewerId { get; init; }
    public DateOnly ReviewedOn { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public long RowVersion { get; set; }
}

internal sealed class RegulationRulePublicationEventRecord
{
    public Guid Id { get; init; }
    public Guid RuleVersionId { get; init; }
    public required string Action { get; init; }
    public Guid Actor { get; init; }
    public DateTime AtUtc { get; init; }
    public string? Note { get; init; }
}
