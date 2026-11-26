using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Land;

internal sealed class LandRevisionRepository(
    BuildMindDbContext context,
    TransactionRunner transactions) : ILandRevisionRepository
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

    public async Task<LandRevisionSaveResult> TrySaveAtomicallyAsync(
        Guid trustedActorId,
        long expectedAuthorizationVersion,
        Guid? expectedBaseRevisionId,
        LandRevision proposedRevision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposedRevision);

        if (trustedActorId == Guid.Empty)
            throw new ArgumentException("A trusted actor is required.", nameof(trustedActorId));

        if (expectedAuthorizationVersion <= 0)
            throw new ArgumentOutOfRangeException(nameof(expectedAuthorizationVersion));

        if (expectedBaseRevisionId == Guid.Empty)
            throw new ArgumentException(
                "Use null when no base revision exists.",
                nameof(expectedBaseRevisionId));

        if (expectedBaseRevisionId is null &&
            proposedRevision.RevisionNumber != 1)
        {
            throw new ArgumentException(
                "The first land revision must be number 1.",
                nameof(proposedRevision));
        }

        var projectId = proposedRevision.ProjectId;
        var record = LandRevisionMapper.ToRecord(proposedRevision);

        try
        {
            return await transactions.ExecuteAsync(
                async token =>
                {
                    // Lock and verify project ownership before reading land revisions.
                    var accessible = await new ProjectMutationAuthorization(context)
                        .LockAndCheckAsync(
                            projectId,
                            trustedActorId,
                            expectedAuthorizationVersion,
                            token)
                        .ConfigureAwait(false);

                    if (!accessible)
                        throw new SaveRejected(LandRevisionSaveStatus.ProjectNotFound);

                    var latest = await context.Set<LandRevisionRecord>()
                        .AsNoTracking()
                        .Where(x => x.ProjectId == projectId)
                        .OrderByDescending(x => x.RevisionNumber)
                        .Select(x => new
                        {
                            x.Id,
                            x.RevisionNumber
                        })
                        .FirstOrDefaultAsync(token)
                        .ConfigureAwait(false);

                    if (expectedBaseRevisionId is null
                        ? latest is not null
                        : latest is null || latest.Id != expectedBaseRevisionId)
                    {
                        throw new SaveRejected(LandRevisionSaveStatus.RevisionConflict);
                    }

                    if (latest is not null &&
                        proposedRevision.RevisionNumber != checked(latest.RevisionNumber + 1))
                    {
                        throw new SaveRejected(LandRevisionSaveStatus.RevisionConflict);
                    }

                    context.Add(record);

                    await context.SaveChangesAsync(token)
                        .ConfigureAwait(false);

                    context.ChangeTracker.Clear();

                    return new LandRevisionSaveResult(
                        LandRevisionSaveStatus.Saved,
                        proposedRevision);
                },
                cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SaveRejected rejected)
        {
            return new LandRevisionSaveResult(rejected.Status);
        }
    }

    private sealed class SaveRejected(LandRevisionSaveStatus status) : Exception
    {
        public LandRevisionSaveStatus Status { get; } = status;
    }
}
