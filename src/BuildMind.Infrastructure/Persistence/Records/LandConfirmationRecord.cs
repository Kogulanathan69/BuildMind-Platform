namespace BuildMind.Infrastructure.Persistence.Records;

internal sealed class LandConfirmationRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid LandRevisionId { get; set; }
    public Guid ConfirmedByUserId { get; set; }
    public DateTimeOffset ConfirmedAtUtc { get; set; }
}
