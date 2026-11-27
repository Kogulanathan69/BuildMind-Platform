using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Land;

internal sealed class LandRevisionRepository(
    BuildMindDbContext context) : ILandRevisionRepository
{
    public async Task<LandRevision?> GetLatestAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var record = await context.Set<LandRevisionRecord>()
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .OrderByDescending(x => x.RevisionNumber)
            .FirstOrDefaultAsync(cancellationToken);

        return record is null ? null : LandRevisionMapper.ToDomain(record);
    }

    public async Task<LandRevision?> GetByIdAsync(
        Guid projectId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        var record = await context.Set<LandRevisionRecord>()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.ProjectId == projectId && x.Id == revisionId,
                cancellationToken);

        return record is null ? null : LandRevisionMapper.ToDomain(record);
    }

    public async Task<LandRevision> AddAsync(
        LandRevision revision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revision);

        var record = LandRevisionMapper.ToRecord(revision);

        await context.Set<LandRevisionRecord>()
            .AddAsync(record, cancellationToken);

        await context.SaveChangesAsync(cancellationToken);

        return LandRevisionMapper.ToDomain(record);
    }
}
