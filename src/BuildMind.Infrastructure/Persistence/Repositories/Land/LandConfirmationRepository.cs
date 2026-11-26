using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Land;

internal sealed class LandConfirmationRepository(
    BuildMindDbContext context,
    TransactionRunner transactions) : ILandConfirmationRepository
{
    public async Task<LandConfirmationSaveResult> ConfirmLatestAsync(
        Guid projectId,
        Guid revisionId,
        Guid trustedActorId,
        long expectedAuthorizationVersion,
        CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || revisionId == Guid.Empty || trustedActorId == Guid.Empty)
            throw new ArgumentException("Confirmation identifiers are required.");

        return await transactions.ExecuteAsync(
            async token =>
            {
                var accessible = await new ProjectMutationAuthorization(context)
                    .LockAndCheckAsync(
                        projectId,
                        trustedActorId,
                        expectedAuthorizationVersion,
                        token);

                if (!accessible)
                    return new LandConfirmationSaveResult(
                        LandConfirmationSaveStatus.ProjectNotFound);

                var latest = await context.Set<LandRevisionRecord>()
                    .AsNoTracking()
                    .Where(x => x.ProjectId == projectId)
                    .OrderByDescending(x => x.RevisionNumber)
                    .Select(x => new { x.Id })
                    .FirstOrDefaultAsync(token);

                if (latest is null || latest.Id != revisionId)
                    return new LandConfirmationSaveResult(
                        LandConfirmationSaveStatus.RevisionConflict);

                var existing = await context.Set<LandConfirmationRecord>()
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.ProjectId == projectId && x.LandRevisionId == revisionId,
                        token);

                if (existing)
                {
                    var saved = await context.Set<LandConfirmationRecord>()
                        .AsNoTracking()
                        .FirstAsync(
                            x => x.ProjectId == projectId && x.LandRevisionId == revisionId,
                            token);

                    return new LandConfirmationSaveResult(
                        LandConfirmationSaveStatus.Confirmed,
                        saved.Id,
                        saved.ConfirmedAtUtc);
                }

                var record = new LandConfirmationRecord
                {
                    Id = Guid.NewGuid(),
                    ProjectId = projectId,
                    LandRevisionId = revisionId,
                    ConfirmedByUserId = trustedActorId,
                    ConfirmedAtUtc = DateTimeOffset.UtcNow
                };

                context.Add(record);
                await context.SaveChangesAsync(token);
                context.ChangeTracker.Clear();

                return new LandConfirmationSaveResult(
                    LandConfirmationSaveStatus.Confirmed,
                    record.Id,
                    record.ConfirmedAtUtc);
            },
            cancellationToken);
    }
}
