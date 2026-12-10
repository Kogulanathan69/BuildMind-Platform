namespace BuildMind.Infrastructure.Persistence.Records.Administration;

internal sealed class SubscriptionEntitlementRecord
{
    public const int PlanCodeMaxLength = 32;
    public const int StatusMaxLength = 16;
    public const int PaymentRefMaxLength = 128;

    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string PlanCode { get; set; }
    public required string Status { get; set; }
    public int? RemainingReportCredits { get; set; }
    public DateTimeOffset ValidFromUtc { get; init; }
    public DateTimeOffset? ExpiresAtUtc { get; set; }
    public required string PaymentReference { get; init; }
    public Guid? GrantedByActorId { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public long RowVersion { get; set; } = 1;
}
