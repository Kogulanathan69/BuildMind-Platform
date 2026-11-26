using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Domain.ValueObjects;

namespace BuildMind.Application.Features.Land.Services;

public sealed class LandConfirmationService(
    ICurrentUser currentUser,
    IProjectRepository projects,
    ILandRevisionRepository revisions,
    ILandConfirmationRepository confirmations)
{
    public async Task<LandConfirmationSaveResult> ConfirmAsync(
        Guid projectId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!currentUser.IsAuthenticated)
            throw new UnauthenticatedAccessException();

        var actorId = currentUser.GetRequiredUserId();

        if (actorId == Guid.Empty || currentUser.UserId != actorId)
            throw new UnauthenticatedAccessException();

        if (projectId == Guid.Empty || revisionId == Guid.Empty)
            throw new ArgumentException("Invalid confirmation identifiers.");

        var project = await projects.GetByIdAndOwnerAsync(
            projectId, actorId, cancellationToken);

        if (project is null)
            throw new KeyNotFoundException("PROJECT_NOT_FOUND");

        var revision = await revisions.GetByIdAsync(
            projectId, revisionId, cancellationToken);

        if (revision is null)
            throw new KeyNotFoundException("LAND_REVISION_NOT_FOUND");

        if (revision.ReportedArea is { } reportedArea &&
            reportedArea.ReviewStatus != ReportedAreaReviewStatus.ManuallyReviewed)
        {
            return new LandConfirmationSaveResult(
                LandConfirmationSaveStatus.ReviewRequired);
        }

        return await confirmations.ConfirmLatestAsync(
            projectId,
            revisionId,
            actorId,
            project.AuthorizationVersion,
            cancellationToken);
    }
}
