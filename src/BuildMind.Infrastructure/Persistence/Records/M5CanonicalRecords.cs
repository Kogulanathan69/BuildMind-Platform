namespace BuildMind.Infrastructure.Persistence.Records;

internal sealed class M5RequirementConfirmationRecord
{
    public Guid ProjectId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid ConfirmationId { get; set; }
    public long RevisionNumber { get; set; }
    public string SnapshotSha256 { get; set; } = string.Empty;
    public Guid ConfirmedActorId { get; set; }
    public long ConfirmedAuthVersion { get; set; }
    public DateTimeOffset ConfirmedAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public Guid? RevokedActorId { get; set; }
    public Guid? RevokeOperationId { get; set; }
}
