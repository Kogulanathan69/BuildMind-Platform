using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class IsolatedRequirementAuthorizationPreparationTests
{
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    [Fact]
    public async Task Authorized_owner_receives_exact_snapshot()
    {
        var expected = Snapshot(Project, Actor);

        var service = Create(
            Actor,
            (_, _, _) => Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Authorized,
                    expected)));

        var actual = await service.PrepareAsync(Project, default);

        Assert.Same(expected, actual);
    }

    [Fact]
    public async Task Denied_owner_gets_no_snapshot()
    {
        var service = Create(
            Actor,
            (_, _, _) => Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Denied)));

        Assert.Null(await service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Wrong_project_snapshot_is_rejected()
    {
        var service = Create(
            Actor,
            (_, _, _) => Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Authorized,
                    Snapshot(Guid.NewGuid(), Actor))));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Wrong_actor_snapshot_is_rejected()
    {
        var service = Create(
            Actor,
            (_, _, _) => Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Authorized,
                    Snapshot(Project, Guid.NewGuid()))));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Empty_project_is_rejected_before_authorization()
    {
        var called = false;

        var service = Create(
            Actor,
            (_, _, _) =>
            {
                called = true;
                return Task.FromResult(
                    new ProjectAuthorizationResult(
                        ProjectAuthorizationStatus.Denied));
            });

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.PrepareAsync(Guid.Empty, default));

        Assert.False(called);
    }

    [Fact]
    public async Task Empty_trusted_actor_is_rejected()
    {
        var service = Create(
            Guid.Empty,
            (_, _, _) => throw new Exception(
                "Authorization must not be invoked"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Cancellation_is_preserved()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var service = Create(
            Actor,
            (_, _, _) => throw new Exception(
                "Authorization must not be invoked"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.PrepareAsync(Project, source.Token));
    }

    [Fact]
    public async Task Authorization_dependency_error_is_not_denial()
    {
        var service = Create(
            Actor,
            (_, _, _) => throw new InvalidOperationException(
                "Dependency unavailable"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Authorization_receives_exact_project_actor_and_token()
    {
        using var source = new CancellationTokenSource();
        var called = false;

        var service = Create(
            Actor,
            (projectId, actorId, token) =>
            {
                called = true;
                Assert.Equal(Project, projectId);
                Assert.Equal(Actor, actorId);
                Assert.Equal(source.Token, token);

                return Task.FromResult(
                    new ProjectAuthorizationResult(
                        ProjectAuthorizationStatus.Authorized,
                        Snapshot(Project, Actor)));
            });

        Assert.NotNull(
            await service.PrepareAsync(Project, source.Token));

        Assert.True(called);
    }

    [Fact]
    public void Null_dependencies_are_rejected()
    {
        var user = new FakeCurrentUser(Actor);
        var authorization = new FakeAuthorization(
            (_, _, _) => Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Denied)));

        Assert.Throws<ArgumentNullException>(
            () => new IsolatedRequirementAuthorizationPreparation(
                null!, authorization));

        Assert.Throws<ArgumentNullException>(
            () => new IsolatedRequirementAuthorizationPreparation(
                user, null!));
    }

    private static ProjectAuthorizationSnapshot Snapshot(
        Guid project,
        Guid actor) =>
        new(project, actor, new AuthorizationVersion(1));

    private static IsolatedRequirementAuthorizationPreparation Create(
        Guid actor,
        Func<Guid, Guid, CancellationToken,
            Task<ProjectAuthorizationResult>> handler) =>
        new(new FakeCurrentUser(actor),
            new FakeAuthorization(handler));

    private sealed class FakeCurrentUser(Guid actor) : ICurrentUser
    {
        public bool IsAuthenticated => actor != Guid.Empty;

        public Guid? UserId =>
            actor == Guid.Empty ? null : actor;

        public IReadOnlySet<string> Roles { get; } =
            new HashSet<string>();

        public Guid GetRequiredUserId() => actor;
    }

    private sealed class FakeAuthorization(
        Func<Guid, Guid, CancellationToken,
            Task<ProjectAuthorizationResult>> handler)
        : IProjectAuthorizationPort
    {
        public Task<ProjectAuthorizationResult> AuthorizeOwnerAsync(
            Guid projectId,
            Guid authenticatedActorId,
            CancellationToken cancellationToken) =>
            handler(projectId, authenticatedActorId, cancellationToken);
    }
}
