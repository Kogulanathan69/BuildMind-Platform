using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;
using BuildMind.Application.Features.Auth.Services;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// M3-specific protected mutation boundary.
/// Reuses M4's transaction and ownership locking infrastructure.
/// Not registered for production.
/// </summary>
internal sealed class M3MutationTransactionBoundary(
    BuildMindDbContext context,
    TransactionRunner transactions, EmailOtpOptions? otpOptions = null)
{
    public Task<T> ExecuteAsync<T>(
        AtomicMutationScope scope,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(operation);

        return transactions.ExecuteAsync(async token =>
        {
            var authorized = await new ProjectMutationAuthorization(context)
                .LockAndCheckAsync(
                    scope.ProjectId,
                    scope.TrustedActorId,
                    scope.AuthorizationVersion.Value,
                    token)
                .ConfigureAwait(false);

            if (!authorized)
                throw new M3MutationAuthorizationDeniedException();

            return await operation(token).ConfigureAwait(false);
        }, cancellationToken);
    }

    public Task<T> ExecuteCandidateTerminalAsync<T>(
        AtomicMutationScope scope,
        long expectedSessionVersion,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(operation);
        if (expectedSessionVersion <= 0)
            throw new M3MutationAuthorizationDeniedException();

        return transactions.ExecuteAsync(async token =>
        {
            var authorized = await new ProjectMutationAuthorization(context)
                .LockAndCheckAsync(
                    scope.ProjectId,
                    scope.TrustedActorId,
                    scope.AuthorizationVersion.Value,
                    token)
                .ConfigureAwait(false);
            if (!authorized)
                throw new M3MutationAuthorizationDeniedException();

            var sessionAuthorized = await new M1MutationSessionGuard(context, otpOptions)
                .LockAndCheckAsync(scope.TrustedActorId, expectedSessionVersion, token)
                .ConfigureAwait(false);
            if (!sessionAuthorized)
            {
                throw new M3MutationAuthorizationDeniedException();
            }

            return await operation(token).ConfigureAwait(false);
        }, cancellationToken);
    }

}

internal sealed class M3MutationAuthorizationDeniedException
    : Exception
{
    public M3MutationAuthorizationDeniedException()
        : base("Protected mutation authorization denied.")
    {
    }
}
