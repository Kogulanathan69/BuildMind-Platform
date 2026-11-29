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

internal sealed class M5ReportRecord
{
    public Guid ProjectId { get; set; }
    public Guid ReportId { get; set; }
    public Guid PlanId { get; set; }
    public Guid ConfirmationId { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string Status { get; set; } = string.Empty;
    public long StateVersion { get; set; } = 1;
    public string? StatePayload { get; set; }
    public string? StateSha256 { get; set; }
    public string? ContentSha256 { get; set; }
    public long? ContentLength { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }
}

internal sealed class M5ArchitectRequestRecord
{
    public Guid ProjectId { get; set; }
    public Guid RequestId { get; set; }
    public Guid? ReportId { get; set; }
    public long StateVersion { get; set; } = 1;
    public string? StatePayload { get; set; }
    public string? StateSha256 { get; set; }
    public Guid RequestedBy { get; set; }
    public Guid RecipientId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

internal sealed class M5ShareConsentRecord
{
    public Guid ProjectId { get; set; }
    public Guid RequestId { get; set; }
    public Guid ConsentId { get; set; }
    public Guid GrantedBy { get; set; }
    public string PolicyVersion { get; set; } = string.Empty;
    public string DocumentsJson { get; set; } = string.Empty;
    public DateTimeOffset GrantedAtUtc { get; set; }
    public DateTimeOffset? WithdrawnAtUtc { get; set; }
    public Guid? WithdrawnBy { get; set; }
}


internal sealed class M5RequirementMutationReceiptRecord
{
    public string OperationKey { get; set; } = "";
    public string ProjectKey { get; set; } = "";
    public string ActorKey { get; set; } = "";
    public long AuthorizationVersion { get; set; }
    public string Fingerprint { get; set; } = "";
    public string RevisionKey { get; set; } = "";
    public string FingerprintProfile { get; set; } = "";
}
