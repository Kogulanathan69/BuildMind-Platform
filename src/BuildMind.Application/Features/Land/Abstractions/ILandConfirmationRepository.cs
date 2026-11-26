namespace BuildMind.Application.Features.Land.Abstractions;

public interface ILandConfirmationRepository
{
    Task<LandConfirmationSaveResult> ConfirmLatestAsync(
        Guid projectId,
        Guid revisionId,
        Guid trustedActorId,
        long expectedAuthorizationVersion,
        CancellationToken cancellationToken);
}
