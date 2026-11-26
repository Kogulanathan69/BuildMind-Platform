using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Land.Abstractions;

public interface ILandRevisionRepository
{
    Task<LandRevision?> GetLatestAsync(
        Guid projectId,
        CancellationToken cancellationToken);

    Task<LandRevision?> GetByIdAsync(
        Guid projectId,
        Guid revisionId,
        CancellationToken cancellationToken);

    Task<LandRevision> AddAsync(
        LandRevision revision,
        CancellationToken cancellationToken);

    Task<LandRevisionSaveResult> TrySaveAtomicallyAsync(
        Guid trustedActorId,
        long expectedAuthorizationVersion,
        Guid? expectedBaseRevisionId,
        LandRevision proposedRevision,
        CancellationToken cancellationToken);
}
