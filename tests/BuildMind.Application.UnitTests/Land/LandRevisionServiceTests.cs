using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.Land.Errors;
using BuildMind.Application.Features.Land.Services;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.UnitTests.Land;

public sealed class LandRevisionServiceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid ProjectId = Guid.NewGuid();

    private const string GeometryJson =
        """{"type":"Polygon","coordinates":[[[0,0],[10,0],[10,20],[0,20],[0,0]]]}""";

    [Fact]
    public async Task PersistValidatedAsync_CreatesFirstRevision_WhenNoBaseRevisionExists()
    {
        var repository = new LandRevisionRepositoryDouble();
        var service = CreateService(repository);
        var candidate = CreateRevision(1);

        var result = await service.PersistValidatedAsync(
            ProjectId, null, candidate, CancellationToken.None);

        Assert.Equal(candidate.Id, result.Id);
        Assert.Equal(1, repository.AddCalls);
    }

    [Fact]
    public async Task PersistValidatedAsync_AcceptsEdit_WhenExpectedBaseIsLatest()
    {
        var latest = CreateRevision(1);
        var candidate = CreateRevision(2);
        var repository = new LandRevisionRepositoryDouble { Latest = latest };
        var service = CreateService(repository);

        var result = await service.PersistValidatedAsync(
            ProjectId, latest.Id, candidate, CancellationToken.None);

        Assert.Equal(candidate.Id, result.Id);
        Assert.Equal(1, repository.AddCalls);
    }

    [Fact]
    public async Task PersistValidatedAsync_RejectsStaleBaseRevision_WithoutSaving()
    {
        var latest = CreateRevision(2);
        var candidate = CreateRevision(3);
        var repository = new LandRevisionRepositoryDouble { Latest = latest };
        var service = CreateService(repository);

        await Assert.ThrowsAsync<LandRevisionConflictException>(() =>
            service.PersistValidatedAsync(
                ProjectId, Guid.NewGuid(), candidate, CancellationToken.None));

        Assert.Equal(0, repository.AddCalls);
    }

    [Fact]
    public async Task PersistValidatedAsync_RejectsMissingBase_WhenRevisionAlreadyExists()
    {
        var latest = CreateRevision(1);
        var candidate = CreateRevision(2);
        var repository = new LandRevisionRepositoryDouble { Latest = latest };
        var service = CreateService(repository);

        await Assert.ThrowsAsync<LandRevisionConflictException>(() =>
            service.PersistValidatedAsync(
                ProjectId, null, candidate, CancellationToken.None));

        Assert.Equal(0, repository.AddCalls);
    }

    [Fact]
    public async Task PersistValidatedAsync_RejectsWrongNextRevisionNumber()
    {
        var latest = CreateRevision(1);
        var candidate = CreateRevision(3);
        var repository = new LandRevisionRepositoryDouble { Latest = latest };
        var service = CreateService(repository);

        await Assert.ThrowsAsync<LandRevisionConflictException>(() =>
            service.PersistValidatedAsync(
                ProjectId, latest.Id, candidate, CancellationToken.None));

        Assert.Equal(0, repository.AddCalls);
    }

    [Fact]
    public async Task PersistValidatedAsync_RejectsNonOwner_WithoutSaving()
    {
        var repository = new LandRevisionRepositoryDouble();
        var service = CreateService(repository, ownsProject: false);
        var candidate = CreateRevision(1);

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.PersistValidatedAsync(
                ProjectId, null, candidate, CancellationToken.None));

        Assert.Equal(0, repository.AddCalls);
    }

    [Fact]
    public async Task PersistValidatedAsync_RejectsUnauthenticatedUser()
    {
        var repository = new LandRevisionRepositoryDouble();
        var service = CreateService(repository, authenticated: false);
        var candidate = CreateRevision(1);

        await Assert.ThrowsAsync<UnauthenticatedAccessException>(() =>
            service.PersistValidatedAsync(
                ProjectId, null, candidate, CancellationToken.None));

        Assert.Equal(0, repository.AddCalls);
    }

    private static LandRevision CreateRevision(long revisionNumber) =>
        LandRevision.Create(
            Guid.NewGuid(),
            ProjectId,
            revisionNumber,
            "draft",
            GeometryJson,
            200,
            60,
            DateTimeOffset.UtcNow);

    private static LandRevisionService CreateService(
        LandRevisionRepositoryDouble repository,
        bool ownsProject = true,
        bool authenticated = true)
    {
        return new LandRevisionService(
            new CurrentUserDouble(authenticated ? UserId : null),
            new ProjectRepositoryDouble(ownsProject),
            repository);
    }

    private sealed class CurrentUserDouble(Guid? userId) : ICurrentUser
    {
        public bool IsAuthenticated => userId.HasValue;
        public Guid? UserId => userId;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();

        public Guid GetRequiredUserId() =>
            userId ?? throw new UnauthenticatedAccessException();
    }

    private sealed class ProjectRepositoryDouble(bool ownsProject)
        : IProjectRepository
    {
        private readonly Project project = Project.Restore(
            ProjectId,
            UserId,
            "Land test project",
            null,
            null,
            "Created",
            1,
            DateTimeOffset.UtcNow,
            null,
            1);

        public Task<Project?> GetByIdAsync(
            Guid id,
            CancellationToken cancellationToken) =>
            Task.FromResult<Project?>(id == ProjectId ? project : null);

        public Task<Project?> GetByIdAndOwnerAsync(
            Guid id,
            Guid ownerId,
            CancellationToken cancellationToken) =>
            Task.FromResult<Project?>(
                ownsProject && id == ProjectId && ownerId == UserId
                    ? project
                    : null);

        public Task<IReadOnlyList<Project>> GetByOwnerIdAsync(
            Guid ownerId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Project>>(
                ownsProject && ownerId == UserId
                    ? new[] { project }
                    : Array.Empty<Project>());

        public Task AddAsync(
            Project project,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<bool> UpdateAsync(
            Project project,
            Guid ownerId,
            long expectedRevision,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class LandRevisionRepositoryDouble : ILandRevisionRepository
    {
        public LandRevision? Latest { get; set; }
        public int AddCalls { get; private set; }

        public Task<LandRevision?> GetLatestAsync(
            Guid projectId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Latest);

        public Task<LandRevision?> GetByIdAsync(
            Guid projectId,
            Guid revisionId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                Latest?.Id == revisionId ? Latest : null);

        public Task<LandRevision> AddAsync(
            LandRevision revision,
            CancellationToken cancellationToken)
        {
            AddCalls++;
            Latest = revision;
            return Task.FromResult(revision);
        }

        public Task<LandRevisionSaveResult> TrySaveAtomicallyAsync(
            Guid trustedActorId,
            long expectedAuthorizationVersion,
            Guid? expectedBaseRevisionId,
            LandRevision proposedRevision,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (expectedBaseRevisionId is null
                ? Latest is not null
                : Latest is null || Latest.Id != expectedBaseRevisionId)
            {
                return Task.FromResult(
                    new LandRevisionSaveResult(
                        LandRevisionSaveStatus.RevisionConflict));
            }

            if (Latest is not null &&
                proposedRevision.RevisionNumber != Latest.RevisionNumber + 1)
            {
                return Task.FromResult(
                    new LandRevisionSaveResult(
                        LandRevisionSaveStatus.RevisionConflict));
            }

            AddCalls++;
            Latest = proposedRevision;

            return Task.FromResult(
                new LandRevisionSaveResult(
                    LandRevisionSaveStatus.Saved,
                    proposedRevision));
        }
    }
}
