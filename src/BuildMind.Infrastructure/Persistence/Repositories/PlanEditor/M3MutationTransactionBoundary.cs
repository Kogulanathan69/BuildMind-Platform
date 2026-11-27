using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// M3-specific protected mutation boundary.
/// Reuses M4's transaction and ownership locking infrastructure.
/// Not registered for production.
/// </summary>
internal sealed class M3MutationTransactionBoundary(
    BuildMindDbContext context,
    TransactionRunner transactions)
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

            var sessions = await context.Database.SqlQuery<LockedSessionRow>($"""
                SELECT is_active AS IsActive, token_version AS TokenVersion
                FROM users
                WHERE id = {scope.TrustedActorId}
                FOR UPDATE
                """).ToListAsync(token).ConfigureAwait(false);
            var session = sessions.SingleOrDefault();
            if (session is null || !session.IsActive ||
                session.TokenVersion != expectedSessionVersion)
            {
                throw new M3MutationAuthorizationDeniedException();
            }

            return await operation(token).ConfigureAwait(false);
        }, cancellationToken);
    }

    private sealed class LockedSessionRow
    {
        public bool IsActive { get; set; }
        public long TokenVersion { get; set; }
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
