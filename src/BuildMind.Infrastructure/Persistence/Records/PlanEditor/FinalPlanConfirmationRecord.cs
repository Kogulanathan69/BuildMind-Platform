namespace BuildMind.Infrastructure.Persistence.Records.PlanEditor;

internal sealed class FinalPlanConfirmationRecord
{
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public Guid ConfirmationId { get; init; }

    public Guid ExactRevisionId { get; init; }
    public Guid LandRevisionId { get; init; }
    public Guid RequirementsRevisionId { get; init; }

    public required string GeometryHash { get; init; }
    public Guid ValidationEvidenceId { get; init; }

    public Guid ConfirmedBy { get; init; }
    public bool WarningAcknowledged { get; init; }
    public DateTimeOffset ConfirmedAtUtc { get; init; }
}
