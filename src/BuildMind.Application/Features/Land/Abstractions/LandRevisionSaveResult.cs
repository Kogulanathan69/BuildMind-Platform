namespace BuildMind.Application.Features.Land.Abstractions;

public enum LandRevisionSaveStatus
{
    Saved,
    RevisionConflict,
    ProjectNotFound
}

public sealed record LandRevisionSaveResult(
    LandRevisionSaveStatus Status,
    BuildMind.Domain.Entities.LandRevision? Revision = null);
