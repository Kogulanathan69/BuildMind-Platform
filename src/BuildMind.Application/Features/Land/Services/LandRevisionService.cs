using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.Land.Errors;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Land.Services;

/// <summary>
/// Authenticated access to project land revisions.
/// Only server-validated revisions can be persisted.
/// </summary>
public sealed class LandRevisionService(
    ICurrentUser currentUser,
    IProjectRepository projects,
    ILandRevisionRepository repository)
{
    public async Task<LandRevision?> GetLatestAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Guid userId = GetAuthenticatedUserId();

        if (projectId == Guid.Empty)
            throw new ArgumentException("INVALID_PROJECT_ID", nameof(projectId));

        var project = await projects.GetByIdAndOwnerAsync(
            projectId,
            userId,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (project is null)
            throw new KeyNotFoundException("PROJECT_NOT_FOUND");

        return await repository.GetLatestAsync(projectId, cancellationToken);
    }

    public async Task<LandRevision> PersistValidatedAsync(
        Guid projectId,
        Guid? expectedBaseRevisionId,
        LandRevision validatedRevision,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(validatedRevision);

        Guid userId = GetAuthenticatedUserId();

        if (projectId == Guid.Empty ||
            validatedRevision.ProjectId != projectId)
        {
            throw new ArgumentException("INVALID_LAND_REVISION");
        }

        // Obtain authorization version from the server-side owned project.
        var project = await projects.GetByIdAndOwnerAsync(
            projectId,
            userId,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (project is null)
            throw new KeyNotFoundException("PROJECT_NOT_FOUND");

        var result = await repository.TrySaveAtomicallyAsync(
            userId,
            project.AuthorizationVersion,
            expectedBaseRevisionId,
            validatedRevision,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        return result.Status switch
        {
            LandRevisionSaveStatus.Saved when result.Revision is not null
                => result.Revision,

            LandRevisionSaveStatus.RevisionConflict
                => throw new LandRevisionConflictException(),

            LandRevisionSaveStatus.ProjectNotFound
                => throw new KeyNotFoundException("PROJECT_NOT_FOUND"),

            _ => throw new InvalidOperationException(
                "The land revision save returned an unexpected result.")
        };
    }

    private Guid GetAuthenticatedUserId()
    {
        if (!currentUser.IsAuthenticated)
            throw new UnauthenticatedAccessException();

        Guid userId = currentUser.GetRequiredUserId();

        if (userId == Guid.Empty || currentUser.UserId != userId)
            throw new UnauthenticatedAccessException();

        return userId;
    }
}
