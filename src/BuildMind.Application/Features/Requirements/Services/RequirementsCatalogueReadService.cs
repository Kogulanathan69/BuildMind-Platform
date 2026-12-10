using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.Features.Requirements.Services;

public sealed class RequirementsCatalogueReadService(
    ICurrentUser user,
    IRequirementCatalogueProvider catalogues,
    IProjectAuthorizationPort authorization)
{
    public async Task<(RequirementsOperationStatus Status, RequirementCatalogue? Catalogue)> GetAsync(
        Guid projectId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty)
            throw new ArgumentException("A project identity is required.", nameof(projectId));

        try
        {
            Guid actor;
            try
            {
                if (!user.IsAuthenticated)
                    return (RequirementsOperationStatus.Unauthenticated, null);

                actor = user.GetRequiredUserId();

                if (actor == Guid.Empty || user.UserId != actor)
                    return (RequirementsOperationStatus.Unauthenticated, null);
            }
            catch (UnauthenticatedAccessException)
            {
                token.ThrowIfCancellationRequested();
                return (RequirementsOperationStatus.Unauthenticated, null);
            }

            var initial = await RequirementsApplicationService.ReadSnapshotAsync(
                authorization, projectId, actor, token).ConfigureAwait(false);

            if (initial is null)
                return (RequirementsOperationStatus.NotFound, null);

            var catalogue = await catalogues.GetForProjectAsync(
                projectId, token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();

            var final = await RequirementsApplicationService.ReadSnapshotAsync(
                authorization, projectId, actor, token).ConfigureAwait(false);

            if (final is null || final.Version != initial.Version)
                return (RequirementsOperationStatus.NotFound, null);

            return catalogue is null
                ? (RequirementsOperationStatus.DependencyUnavailable, null)
                : (RequirementsOperationStatus.Success, catalogue);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (RequirementsOperationStatus.DependencyUnavailable, null);
        }
        catch (TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return (RequirementsOperationStatus.DependencyTimeout, null);
        }
        catch (DependencyFailureException exception)
        {
            token.ThrowIfCancellationRequested();

            return (exception.Kind switch
            {
                DependencyFailureKind.Timeout =>
                    RequirementsOperationStatus.DependencyTimeout,
                DependencyFailureKind.Disabled or DependencyFailureKind.Unavailable =>
                    RequirementsOperationStatus.DependencyUnavailable,
                _ => RequirementsOperationStatus.InvalidDependencyResponse
            }, null);
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or OverflowException)
        {
            token.ThrowIfCancellationRequested();
            return (RequirementsOperationStatus.InvalidDependencyResponse, null);
        }
    }
}
