namespace BuildMind.Application.Features.Land.Abstractions;

public enum LandConfirmationSaveStatus
{
    Confirmed,
    RevisionConflict,
    ProjectNotFound,
    ReviewRequired
}

public sealed record LandConfirmationSaveResult(
    LandConfirmationSaveStatus Status,
    Guid? ConfirmationId = null,
    DateTimeOffset? ConfirmedAtUtc = null);
