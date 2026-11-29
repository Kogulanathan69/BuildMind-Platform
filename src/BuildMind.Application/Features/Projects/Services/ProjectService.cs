using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Projects.DTOs;
using BuildMind.Application.Features.Projects.Validators;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Projects.Services;

public enum ProjectOperationStatus
{
    Success,
    Unauthenticated,
    ValidationFailed,
    NotFound,
    RevisionConflict
}

public sealed record ProjectOperationResult<T>(
    ProjectOperationStatus Status,
    T? Value = null) where T : class;

public sealed record PagedProjectsResult(
    IReadOnlyList<ProjectResponse> Items,
    int Offset,
    int Limit,
    int TotalCount,
    bool HasMore);

public sealed record CreateProjectOutcome(
    ProjectResponse Project,
    bool Created);

public interface IProjectLifecycleWriter
{
    Task<ProjectOperationResult<Project>> TransitionAsync(
        Guid projectId,
        Guid currentOwnerId,
        long expectedRevision,
        string newStatus,
        Guid? newOwnerId,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

public interface IProjectIdempotencyStore
{
    Task<(string RequestFingerprint, Guid ProjectId)?> FindAsync(Guid ownerId, string key, CancellationToken cancellationToken);
    Task<(bool Recorded, string ExistingFingerprint, Guid ExistingProjectId)> TryRecordAsync(
        Guid ownerId, string key, string requestFingerprint, Guid projectId, CancellationToken cancellationToken);
}

public sealed class InMemoryProjectIdempotencyStore : IProjectIdempotencyStore
{
    private readonly ConcurrentDictionary<(Guid OwnerId, string Key), (string Fingerprint, Guid ProjectId)> _entries = new();

    public Task<(string RequestFingerprint, Guid ProjectId)?> FindAsync(Guid ownerId, string key, CancellationToken cancellationToken) =>
        Task.FromResult(_entries.TryGetValue((ownerId, key), out var entry)
            ? ((string, Guid)?)entry
            : null);

    public Task<(bool Recorded, string ExistingFingerprint, Guid ExistingProjectId)> TryRecordAsync(
        Guid ownerId, string key, string requestFingerprint, Guid projectId, CancellationToken cancellationToken)
    {
        var added = _entries.TryAdd((ownerId, key), (requestFingerprint, projectId));
        if (added)
            return Task.FromResult((true, requestFingerprint, projectId));
        var existing = _entries[(ownerId, key)];
        return Task.FromResult((false, existing.Fingerprint, existing.ProjectId));
    }
}

public sealed partial class ProjectService
{
    public const int DefaultPageLimit = 50;
    public const int MaxPageLimit = 100;
    public const int MaxPageOffset = 10_000;

    private readonly IProjectRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly IProjectIdempotencyStore _idempotency;
    private readonly IProjectLifecycleWriter? _lifecycleWriter;

    public ProjectService(
        IProjectRepository repository,
        ICurrentUser currentUser,
        TimeProvider timeProvider)
        : this(repository, currentUser, timeProvider, null, null)
    {
    }

    public ProjectService(
        IProjectRepository repository,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        IProjectIdempotencyStore? idempotencyStore,
        IProjectLifecycleWriter? lifecycleWriter = null)
    {
        _repository = repository;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _idempotency = idempotencyStore ?? new InMemoryProjectIdempotencyStore();
        _lifecycleWriter = lifecycleWriter;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{8,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdempotencyKeyPattern();

    private Guid? OwnerId =>
        _currentUser.IsAuthenticated &&
        _currentUser.UserId is Guid id &&
        id != Guid.Empty ? id : null;

    public async Task<ProjectOperationResult<ProjectResponse>> CreateAsync(
        CreateProjectRequest request,
        CancellationToken cancellationToken)
    {
        var outcome = await CreateWithIdempotencyAsync(request, null, cancellationToken).ConfigureAwait(false);
        return new(outcome.Status, outcome.Value?.Project);
    }

    public async Task<ProjectOperationResult<CreateProjectOutcome>> CreateWithIdempotencyAsync(
        CreateProjectRequest request,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (OwnerId is not Guid owner)
            return new(ProjectOperationStatus.Unauthenticated);

        if (idempotencyKey is not null && !IdempotencyKeyPattern().IsMatch(idempotencyKey))
            return new(ProjectOperationStatus.ValidationFailed);

        if (!new CreateProjectRequestValidator()
            .Validate(request).IsValid)
        {
            return new(ProjectOperationStatus.ValidationFailed);
        }

        var normalizedName = request.Name.Trim();
        var normalizedType = request.ProjectType.Trim();
        var fingerprint = ComputeCreateFingerprint(normalizedName, normalizedType, request.LocationReference);

        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.FindAsync(owner, idempotencyKey, cancellationToken).ConfigureAwait(false);
            if (existing is { } entry)
            {
                if (!string.Equals(entry.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                    return new(ProjectOperationStatus.RevisionConflict);
                var existingProject = await _repository.GetByIdAndOwnerAsync(entry.ProjectId, owner, cancellationToken).ConfigureAwait(false);
                if (existingProject is not null)
                    return new(ProjectOperationStatus.Success, new(Map(existingProject), Created: false));
                return new(ProjectOperationStatus.RevisionConflict);
            }
        }

        var project = new Project
        {
            OwnerId = owner,
            Name = normalizedName,
            ProjectType = normalizedType,
            LocationReference = request.LocationReference,
            CreatedAtUtc = _timeProvider.GetUtcNow()
        };

        await _repository.AddAsync(
            project, cancellationToken);

        if (idempotencyKey is not null)
        {
            var recorded = await _idempotency.TryRecordAsync(owner, idempotencyKey, fingerprint, project.Id, cancellationToken)
                .ConfigureAwait(false);
            if (!recorded.Recorded)
            {
                if (!string.Equals(recorded.ExistingFingerprint, fingerprint, StringComparison.Ordinal))
                    return new(ProjectOperationStatus.RevisionConflict);
                var winner = await _repository.GetByIdAndOwnerAsync(recorded.ExistingProjectId, owner, cancellationToken).ConfigureAwait(false);
                if (winner is not null)
                    return new(ProjectOperationStatus.Success, new(Map(winner), Created: false));
            }
        }

        return new(
            ProjectOperationStatus.Success,
            new(Map(project), Created: true));
    }

    public async Task<ProjectOperationResult<ProjectResponse>> GetAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        if (OwnerId is not Guid owner)
            return new(ProjectOperationStatus.Unauthenticated);

        var project = await _repository.GetByIdAndOwnerAsync(
            projectId, owner, cancellationToken);

        if (project is null ||
      project.Id != projectId ||
      project.OwnerId != owner)
            return new(ProjectOperationStatus.NotFound);

        return new(
            ProjectOperationStatus.Success,
            Map(project));
    }

    public async Task<ProjectOperationResult<IReadOnlyList<ProjectResponse>>>
        ListAsync(CancellationToken cancellationToken)
    {
        if (OwnerId is not Guid owner)
            return new(ProjectOperationStatus.Unauthenticated);

        var projects = await _repository.GetByOwnerIdAsync(
            owner, cancellationToken);

        var response = projects
            .Where(p => p.OwnerId == owner)
            .Select(Map)
            .ToArray();

        return new(ProjectOperationStatus.Success, response);
    }

    public async Task<ProjectOperationResult<PagedProjectsResult>> ListPagedAsync(
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        if (OwnerId is not Guid owner)
            return new(ProjectOperationStatus.Unauthenticated);

        if (offset is < 0 or > MaxPageOffset || limit is < 1 or > MaxPageLimit)
            return new(ProjectOperationStatus.ValidationFailed);

        var (items, total) = await _repository.GetPagedByOwnerIdAsync(owner, offset, limit, cancellationToken)
            .ConfigureAwait(false);

        var mapped = items.Where(p => p.OwnerId == owner).Select(Map).ToArray();
        var hasMore = offset + mapped.Length < total;
        return new(ProjectOperationStatus.Success, new(mapped, offset, limit, total, hasMore));
    }

    public async Task<ProjectOperationResult<ProjectResponse>> UpdateAsync(
        Guid projectId,
        UpdateProjectRequest request,
        CancellationToken cancellationToken)
    {
        if (OwnerId is not Guid owner)
            return new(ProjectOperationStatus.Unauthenticated);

        if (!new UpdateProjectRequestValidator()
            .Validate(request).IsValid)
        {
            return new(ProjectOperationStatus.ValidationFailed);
        }

        var project = await _repository.GetByIdAndOwnerAsync(
            projectId, owner, cancellationToken);

        if (project is null || project.OwnerId != owner)
            return new(ProjectOperationStatus.NotFound);

        if (project.Revision != request.Revision ||
            project.Revision == long.MaxValue)
        {
            return new(ProjectOperationStatus.RevisionConflict);
        }

        var updated = project.WithUpdatedDetails(
            request.Name,
            request.ProjectType,
            request.LocationReference,
            _timeProvider.GetUtcNow());

        var saved = await _repository.UpdateAsync(
            updated,
            owner,
            request.Revision,
            cancellationToken);

        if (!saved)
            return new(ProjectOperationStatus.RevisionConflict);

        return new(
            ProjectOperationStatus.Success,
            Map(updated));
    }

    public Task<ProjectOperationResult<ProjectResponse>> ArchiveAsync(
        Guid projectId, long expectedRevision, CancellationToken cancellationToken) =>
        TransitionLifecycleAsync(projectId, expectedRevision, "Archived", null, cancellationToken);

    public Task<ProjectOperationResult<ProjectResponse>> RestoreAsync(
        Guid projectId, long expectedRevision, CancellationToken cancellationToken) =>
        TransitionLifecycleAsync(projectId, expectedRevision, "Created", null, cancellationToken);

    public Task<ProjectOperationResult<ProjectResponse>> TransferOwnershipAsync(
        Guid projectId, Guid newOwnerId, long expectedRevision, CancellationToken cancellationToken)
    {
        if (newOwnerId == Guid.Empty)
            return Task.FromResult(new ProjectOperationResult<ProjectResponse>(ProjectOperationStatus.ValidationFailed));
        return TransitionLifecycleAsync(projectId, expectedRevision, "Active", newOwnerId, cancellationToken);
    }

    private async Task<ProjectOperationResult<ProjectResponse>> TransitionLifecycleAsync(
        Guid projectId, long expectedRevision, string targetStatus, Guid? newOwnerId, CancellationToken cancellationToken)
    {
        if (OwnerId is not Guid owner)
            return new(ProjectOperationStatus.Unauthenticated);
        if (projectId == Guid.Empty || expectedRevision < 1)
            return new(ProjectOperationStatus.ValidationFailed);

        var now = _timeProvider.GetUtcNow();
        if (_lifecycleWriter is not null)
        {
            var written = await _lifecycleWriter.TransitionAsync(
                projectId, owner, expectedRevision, targetStatus, newOwnerId, now, cancellationToken).ConfigureAwait(false);
            return written.Status == ProjectOperationStatus.Success && written.Value is not null
                ? new(ProjectOperationStatus.Success, Map(written.Value))
                : new(written.Status);
        }

        var existing = await _repository.GetByIdAndOwnerAsync(projectId, owner, cancellationToken).ConfigureAwait(false);
        if (existing is null || existing.OwnerId != owner)
            return new(ProjectOperationStatus.NotFound);
        if (existing.Revision != expectedRevision || existing.Revision == long.MaxValue)
            return new(ProjectOperationStatus.RevisionConflict);

        var finalStatus = newOwnerId is not null ? existing.Status : targetStatus;
        var next = existing.WithLifecycleTransition(finalStatus, newOwnerId, now);
        var saved = await _repository.UpdateAsync(next, owner, expectedRevision, cancellationToken).ConfigureAwait(false);
        return saved ? new(ProjectOperationStatus.Success, Map(next)) : new(ProjectOperationStatus.RevisionConflict);
    }

    private static string ComputeCreateFingerprint(string name, string projectType, string? locationReference)
    {
        var payload = $"{name}\n{projectType}\n{locationReference ?? string.Empty}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static ProjectResponse Map(Project project)
    {
        return new ProjectResponse
        {
            Id = project.Id,
            Name = project.Name,
            ProjectType = project.ProjectType,
            LocationReference = project.LocationReference,
            Status = project.Status,
            Revision = project.Revision,
            CreatedAtUtc = project.CreatedAtUtc,
            UpdatedAtUtc = project.UpdatedAtUtc
        };
    }
}