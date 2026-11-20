using System.Collections.Concurrent;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Users.Abstractions;
using BuildMind.Application.Features.Users.DTOs;
using BuildMind.Domain.Entities;

namespace BuildMind.Infrastructure.Tests.Support;

/// <summary>
/// In-memory stand-in for the M1 MySQL repositories, used only to host the real API composition root in tests
/// without a database. Persistence semantics (atomic SQL, constraints) are covered by the MySQL live tests.
/// </summary>
public sealed class InMemoryM1Store : IUserRepository, IUserProfileRepository, IProjectRepository
{
    private readonly ConcurrentDictionary<Guid, User> _users = new();
    private readonly ConcurrentDictionary<Guid, Project> _projects = new();
    private readonly object _gate = new();

    public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(_users.GetValueOrDefault(id));

    public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        Task.FromResult(_users.Values.SingleOrDefault(u => u.NormalizedEmail == normalizedEmail));

    public Task<bool> ExistsByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        Task.FromResult(_users.Values.Any(u => u.NormalizedEmail == normalizedEmail));

    public Task AddAsync(User user, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_users.Values.Any(u => u.NormalizedEmail == user.NormalizedEmail))
            {
                throw new DuplicateEmailException();
            }

            _users[user.Id] = user;
        }

        return Task.CompletedTask;
    }

    public Task UpdateAsync(User user, CancellationToken cancellationToken)
    {
        _users[user.Id] = user;
        return Task.CompletedTask;
    }

    /// <summary>Test helper: replaces a user's active flag (an administrator disabling the account).</summary>
    public void SetActive(Guid userId, bool isActive)
    {
        var u = _users[userId];
        _users[userId] = User.Restore(u.Id, u.Email, u.NormalizedEmail, u.PasswordHash, u.FullName, u.PhoneNumber,
            isActive, u.CreatedAtUtc);
    }

    Task<ProfileResponse?> IUserProfileRepository.GetAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(_users.TryGetValue(userId, out var u) ? Profile(u) : null);

    Task<ProfileResponse?> IUserProfileRepository.UpdateAsync(
        Guid userId, string fullName, string? phoneNumber, CancellationToken cancellationToken)
    {
        if (!_users.TryGetValue(userId, out var u))
        {
            return Task.FromResult<ProfileResponse?>(null);
        }

        u.FullName = fullName;
        u.PhoneNumber = phoneNumber;
        return Task.FromResult<ProfileResponse?>(Profile(u));
    }

    Task<Project?> IProjectRepository.GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(_projects.GetValueOrDefault(id));

    public Task<Project?> GetByIdAndOwnerAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult(_projects.TryGetValue(id, out var p) && p.OwnerId == ownerId ? p : null);

    public Task<IReadOnlyList<Project>> GetByOwnerIdAsync(Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Project>>(_projects.Values.Where(p => p.OwnerId == ownerId).ToArray());

    public Task AddAsync(Project project, CancellationToken cancellationToken)
    {
        _projects[project.Id] = project;
        return Task.CompletedTask;
    }

    public Task<bool> UpdateAsync(Project project, Guid ownerId, long expectedRevision, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(project.Id, out var current) || current.OwnerId != ownerId
                || current.Revision != expectedRevision || project.Revision != expectedRevision + 1)
            {
                return Task.FromResult(false);
            }

            _projects[project.Id] = project;
            return Task.FromResult(true);
        }
    }

    private static ProfileResponse Profile(User u) => new()
    {
        Id = u.Id,
        Email = u.Email,
        FullName = u.FullName,
        PhoneNumber = u.PhoneNumber,
        IsActive = u.IsActive,
        CreatedAtUtc = u.CreatedAtUtc,
    };
}
