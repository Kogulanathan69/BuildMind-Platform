using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Land.Services;

/// <summary>
/// Authenticated access to project land revisions.
/// PersistValidatedAsync accepts only a revision produced by a trusted
/// geometry-validation flow. It does not validate client geometry or metrics.
/// </summary>
public sealed class LandRevisionService(
    ICurrentUser currentUser,
    IProjectOwnershipGate ownershipGate,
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

        bool ownsProject = await ownershipGate.OwnsProjectAsync(
            projectId, userId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (!ownsProject)
            throw new KeyNotFoundException("PROJECT_NOT_FOUND");

        return await repository.GetLatestAsync(projectId, cancellationToken);
    }

    public async Task<LandRevision> PersistValidatedAsync(
        Guid projectId,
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

        bool ownsProject = await ownershipGate.OwnsProjectAsync(
            projectId, userId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (!ownsProject)
            throw new KeyNotFoundException("PROJECT_NOT_FOUND");

        LandRevision? latest = await repository.GetLatestAsync(
            projectId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        long expectedRevisionNumber = latest is null
            ? 1
            : checked(latest.RevisionNumber + 1);

        if (validatedRevision.RevisionNumber != expectedRevisionNumber)
            throw new InvalidOperationException("LAND_REVISION_NUMBER_CONFLICT");

        return await repository.AddAsync(
            validatedRevision, cancellationToken);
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
