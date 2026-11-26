using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.Land.Contracts;
using BuildMind.Application.Features.PlanEditor.Confirmation;

namespace BuildMind.Application.Features.Land.Services;

/// <summary>
/// Validates candidate land geometry for an authenticated project owner.
/// Validation does not persist a revision or establish legal boundary status.
/// </summary>
public sealed class LandGeometryValidationService(
    ICurrentUser currentUser,
    IProjectOwnershipGate ownershipGate,
    ILandGeometryValidator validator)
{
    public async Task<LandGeometryValidationResult> ValidateAsync(
        Guid projectId,
        LandGeometryValidationRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);

        if (!currentUser.IsAuthenticated)
            throw new UnauthenticatedAccessException();

        Guid userId = currentUser.GetRequiredUserId();

        if (userId == Guid.Empty || currentUser.UserId != userId)
            throw new UnauthenticatedAccessException();

        if (projectId == Guid.Empty)
            throw new ArgumentException("INVALID_PROJECT_ID", nameof(projectId));

        bool ownsProject = await ownershipGate.OwnsProjectAsync(
            projectId, userId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (!ownsProject)
            throw new KeyNotFoundException("PROJECT_NOT_FOUND");

        return await validator.ValidateAsync(request, cancellationToken);
    }
}
