using BuildMind.Application.Features.Generation.Services;
using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.Integration;

/// <summary>Isolated D05 owner-authorization bridge contract tests; no fabricated database/session authority.</summary>
public sealed class M6GenerationOwnerAuthorizationBridgeTests
{
    private static readonly Guid ProjectId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ActorId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    private static ProjectAuthorizationResult Authorized(Guid? projectId = null, Guid? actorId = null, long version = 7) =>
        new(ProjectAuthorizationStatus.Authorized,
            new ProjectAuthorizationSnapshot(projectId ?? ProjectId, actorId ?? ActorId, new AuthorizationVersion(version)));

    [Fact]
    public async Task Delegates_exact_project_and_actor_to_canonical_port_and_preserves_version()
    {
        var source = new StubProjectAuthorization((p, a, _) => Task.FromResult(Authorized()));
        var bridge = new M6GenerationOwnerAuthorizationBridge(source);
        var result = await bridge.AuthorizeOwnerAsync(ProjectId, ActorId, CancellationToken.None);

        Assert.Equal(GenerationAuthorizationStatus.Authorized, result.Status);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(ProjectId, result.Snapshot.ProjectId);
        Assert.Equal(ActorId, result.Snapshot.ActorId);
        Assert.Equal(7, result.Snapshot.AuthorizationVersion);
        Assert.Equal((ProjectId, ActorId), Assert.Single(source.Requests));
    }

    [Fact]
    public async Task Explicit_denial_never_returns_authority()
    {
        var source = new StubProjectAuthorization((_, _, _) =>
            Task.FromResult(new ProjectAuthorizationResult(ProjectAuthorizationStatus.Denied)));
        var result = await new M6GenerationOwnerAuthorizationBridge(source)
            .AuthorizeOwnerAsync(ProjectId, ActorId, CancellationToken.None);

        Assert.Equal(GenerationAuthorizationStatus.Denied, result.Status);
        Assert.Null(result.Snapshot);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Empty_project_or_actor_fails_closed_without_calling_canonical_port(bool emptyProject, bool emptyActor)
    {
        var source = new StubProjectAuthorization((_, _, _) => Task.FromResult(Authorized()));
        var result = await new M6GenerationOwnerAuthorizationBridge(source).AuthorizeOwnerAsync(
            emptyProject ? Guid.Empty : ProjectId,
            emptyActor ? Guid.Empty : ActorId,
            CancellationToken.None);

        Assert.Equal(GenerationAuthorizationStatus.Denied, result.Status);
        Assert.Null(result.Snapshot);
        Assert.Empty(source.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mismatched_authority_snapshot_fails_closed(bool wrongProject)
    {
        var source = new StubProjectAuthorization((_, _, _) => Task.FromResult(
            Authorized(
                projectId: wrongProject ? Guid.NewGuid() : ProjectId,
                actorId: wrongProject ? ActorId : Guid.NewGuid())));
        var result = await new M6GenerationOwnerAuthorizationBridge(source)
            .AuthorizeOwnerAsync(ProjectId, ActorId, CancellationToken.None);

        Assert.Equal(GenerationAuthorizationStatus.Denied, result.Status);
        Assert.Null(result.Snapshot);
    }

    [Fact]
    public async Task Cancellation_is_propagated_before_any_authorization_query()
    {
        var source = new StubProjectAuthorization((_, _, _) => Task.FromResult(Authorized()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M6GenerationOwnerAuthorizationBridge(source)
                .AuthorizeOwnerAsync(ProjectId, ActorId, cancellation.Token));
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task Canonical_dependency_failure_is_not_converted_into_authorization_success()
    {
        var source = new StubProjectAuthorization((_, _, _) =>
            Task.FromException<ProjectAuthorizationResult>(new InvalidOperationException("database unavailable")));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M6GenerationOwnerAuthorizationBridge(source)
                .AuthorizeOwnerAsync(ProjectId, ActorId, CancellationToken.None));
    }

    [Fact]
    public void Registration_requires_exactly_one_existing_canonical_authorization_port()
    {
        var missing = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => missing.AddM6GenerationOwnerAuthorizationBridge());

        var duplicated = new ServiceCollection();
        duplicated.AddSingleton<IProjectAuthorizationPort>(new StubProjectAuthorization((_, _, _) => Task.FromResult(Authorized())));
        duplicated.AddSingleton<IProjectAuthorizationPort>(new StubProjectAuthorization((_, _, _) => Task.FromResult(Authorized())));
        Assert.Throws<InvalidOperationException>(() => duplicated.AddM6GenerationOwnerAuthorizationBridge());
    }

    [Fact]
    public void Registration_refuses_competing_generation_port()
    {
        var services = new ServiceCollection();
        var canonical = new StubProjectAuthorization((_, _, _) => Task.FromResult(Authorized()));
        services.AddSingleton<IProjectAuthorizationPort>(canonical);
        services.AddSingleton<IGenerationAuthorizationPort>(new M6GenerationOwnerAuthorizationBridge(canonical));
        Assert.Throws<InvalidOperationException>(() => services.AddM6GenerationOwnerAuthorizationBridge());
    }

    [Fact]
    public void Opt_in_registration_adds_only_authorization_bridge_not_orchestrator()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IProjectAuthorizationPort>(
            new StubProjectAuthorization((_, _, _) => Task.FromResult(Authorized())));
        services.AddM6GenerationOwnerAuthorizationBridge();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.IsType<M6GenerationOwnerAuthorizationBridge>(
            scope.ServiceProvider.GetRequiredService<IGenerationAuthorizationPort>());
        Assert.Null(scope.ServiceProvider.GetService<IGenerationJobOrchestrator>());
    }

    private sealed class StubProjectAuthorization(
        Func<Guid, Guid, CancellationToken, Task<ProjectAuthorizationResult>> implementation)
        : IProjectAuthorizationPort
    {
        public List<(Guid, Guid)> Requests { get; } = [];

        public Task<ProjectAuthorizationResult> AuthorizeOwnerAsync(
            Guid projectId, Guid actorId, CancellationToken cancellationToken)
        {
            Requests.Add((projectId, actorId));
            return implementation(projectId, actorId, cancellationToken);
        }
    }
}
