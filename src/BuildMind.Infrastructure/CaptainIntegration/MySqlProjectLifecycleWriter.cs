using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Projects.Services;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration;

/// <summary>
/// Owner-scoped transactional lifecycle transitions (Archive / Restore / Ownership Transfer) following the global
/// lock hierarchy (<c>users -> projects</c>) and advancing both <c>Revision</c> and <c>AuthorizationVersion</c>.
/// </summary>
internal sealed class MySqlProjectLifecycleWriter(
    BuildMindDbContext context,
    TransactionRunner transactions) : IProjectLifecycleWriter
{
    public Task<ProjectOperationResult<Project>> TransitionAsync(
        Guid projectId, Guid currentOwnerId, long expectedRevision, string newStatus,
        Guid? newOwnerId, DateTimeOffset now, CancellationToken cancellationToken) =>
        transactions.ExecuteAsync(async inner =>
        {
            var actorRow = await LockUserAsync(currentOwnerId, inner).ConfigureAwait(false);
            if (actorRow is null || !actorRow.IsActive)
                return new ProjectOperationResult<Project>(ProjectOperationStatus.NotFound);

            if (newOwnerId is { } recipient && recipient != currentOwnerId)
            {
                var targetUser = await LockUserAsync(recipient, inner).ConfigureAwait(false);
                if (targetUser is null || !targetUser.IsActive)
                    return new ProjectOperationResult<Project>(ProjectOperationStatus.ValidationFailed);
            }

            var projectRow = await context.Set<ProjectRecord>()
                .FromSqlInterpolated($"SELECT * FROM projects WHERE id = {projectId} AND owner_id = {currentOwnerId} FOR UPDATE")
                .SingleOrDefaultAsync(inner)
                .ConfigureAwait(false);
            if (projectRow is null)
                return new ProjectOperationResult<Project>(ProjectOperationStatus.NotFound);

            if (projectRow.Revision != expectedRevision || projectRow.Revision == long.MaxValue || projectRow.AuthorizationVersion == long.MaxValue)
                return new ProjectOperationResult<Project>(ProjectOperationStatus.RevisionConflict);

            projectRow.Status = newOwnerId is not null ? projectRow.Status : newStatus.Trim();
            if (newOwnerId is { } targetOwner)
                projectRow.OwnerId = targetOwner;
            projectRow.Revision++;
            projectRow.AuthorizationVersion++;
            projectRow.UpdatedAtUtc = now;

            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            return new ProjectOperationResult<Project>(ProjectOperationStatus.Success, Project.Restore(
                projectRow.Id, projectRow.OwnerId, projectRow.Name, projectRow.ProjectType,
                projectRow.LocationReference, projectRow.Status, projectRow.Revision,
                projectRow.CreatedAtUtc, projectRow.UpdatedAtUtc, projectRow.AuthorizationVersion));
        }, cancellationToken);

    private Task<UserRecord?> LockUserAsync(Guid userId, CancellationToken token) =>
        context.Set<UserRecord>()
            .FromSqlInterpolated($"SELECT * FROM users WHERE id = {userId} FOR UPDATE")
            .SingleOrDefaultAsync(token);
}
