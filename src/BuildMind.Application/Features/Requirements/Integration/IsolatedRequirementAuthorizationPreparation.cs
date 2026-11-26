using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.Features.Requirements.Integration;

/// <summary>
/// Isolated M5 authorization preparation.
/// Not a production mutation or transaction-time authorization boundary.
/// Do not register in production DI without separate approval.
/// </summary>
public sealed class IsolatedRequirementAuthorizationPreparation
{
    private readonly ICurrentUser _currentUser;
    private readonly IProjectAuthorizationPort _authorization;

    public IsolatedRequirementAuthorizationPreparation(
        ICurrentUser currentUser,
        IProjectAuthorizationPort authorization)
    {
        _currentUser = currentUser
            ?? throw new ArgumentNullException(nameof(currentUser));

        _authorization = authorization
            ?? throw new ArgumentNullException(nameof(authorization));
    }

    public async Task<ProjectAuthorizationSnapshot?> PrepareAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty)
            throw new ArgumentException(
                "Project ID is required.", nameof(projectId));

        // Identity is obtained only from the trusted host boundary.
        var actorId = _currentUser.GetRequiredUserId();

        if (actorId == Guid.Empty)
            throw new InvalidOperationException(
                "The trusted identity returned an empty actor.");

        if (!_currentUser.IsAuthenticated ||
            _currentUser.UserId != actorId)
        {
            throw new BuildMind.Application.Abstractions.Errors.UnauthenticatedAccessException();
        }

        var result = await _authorization.AuthorizeOwnerAsync(
            projectId, actorId, cancellationToken)
            .ConfigureAwait(false);

        if (result is null)
            throw new InvalidOperationException(
                "Authorization returned no result.");

        if (result.Status == ProjectAuthorizationStatus.Denied)
        {
            if (result.Snapshot is not null)
                throw new InvalidOperationException(
                    "Denied authorization exposed a snapshot.");

            return null;
        }

        if (result.Status != ProjectAuthorizationStatus.Authorized)
            throw new InvalidOperationException(
                "Unknown authorization outcome.");

        var snapshot = result.Snapshot
            ?? throw new InvalidOperationException(
                "Authorized outcome has no snapshot.");

        if (snapshot.ProjectId != projectId ||
            snapshot.ActorId != actorId ||
            !snapshot.Version.IsValid)
        {
            throw new InvalidOperationException(
                "Inconsistent authorization evidence.");
        }

        // This is preparation evidence only.
        // M4 must revalidate current ownership/version inside its
        // protected database transaction before any mutation.
        return snapshot;
    }
}
