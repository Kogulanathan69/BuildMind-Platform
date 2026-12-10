using BuildMind.Domain.Entities;

namespace BuildMind.Application.Abstractions;

public interface IProjectRepository
{
    Task<Project?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<Project?> GetByIdAndOwnerAsync(
        Guid id,
        Guid ownerId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Project>> GetByOwnerIdAsync(
        Guid ownerId,
        CancellationToken cancellationToken);

    async Task<(IReadOnlyList<Project> Items, int TotalCount)> GetPagedByOwnerIdAsync(
        Guid ownerId,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        var all = await GetByOwnerIdAsync(ownerId, cancellationToken).ConfigureAwait(false);
        var owned = all.Where(p => p.OwnerId == ownerId).ToArray();
        return (owned.Skip(offset).Take(limit).ToArray(), owned.Length);
    }

    Task AddAsync(
        Project project,
        CancellationToken cancellationToken);

    Task<bool> UpdateAsync(
        Project project,
        Guid ownerId,
        long expectedRevision,
        CancellationToken cancellationToken);
}