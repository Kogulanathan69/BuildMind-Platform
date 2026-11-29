using BuildMind.Application.Features.Projects.Services;
using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Projects;

internal sealed class MySqlProjectIdempotencyStore(BuildMindDbContext context, TimeProvider time) : IProjectIdempotencyStore
{
    public async Task<(string RequestFingerprint, Guid ProjectId)?> FindAsync(Guid ownerId, string key, CancellationToken cancellationToken)
    {
        var row = await context.Set<ProjectIdempotencyRecord>()
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.OwnerId == ownerId && r.IdempotencyKey == key, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : (row.RequestFingerprint, row.ProjectId);
    }

    public async Task<(bool Recorded, string ExistingFingerprint, Guid ExistingProjectId)> TryRecordAsync(
        Guid ownerId, string key, string requestFingerprint, Guid projectId, CancellationToken cancellationToken)
    {
        var record = new ProjectIdempotencyRecord
        {
            OwnerId = ownerId,
            IdempotencyKey = key,
            RequestFingerprint = requestFingerprint,
            ProjectId = projectId,
            CreatedAtUtc = time.GetUtcNow(),
        };
        context.Add(record);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return (true, requestFingerprint, projectId);
        }
        catch (DbUpdateException)
        {
            context.Entry(record).State = EntityState.Detached;
            var existing = await context.Set<ProjectIdempotencyRecord>()
                .AsNoTracking()
                .SingleOrDefaultAsync(r => r.OwnerId == ownerId && r.IdempotencyKey == key, cancellationToken)
                .ConfigureAwait(false);
            if (existing is null)
                throw;
            return (false, existing.RequestFingerprint, existing.ProjectId);
        }
    }
}
