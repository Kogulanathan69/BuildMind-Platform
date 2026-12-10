using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class M5AdditionalAuthorizationSecurityTests
{
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    [Fact]
    public async Task Unauthenticated_identity_is_rejected()
    {
        var service = Create(
            new TestUser(false, Actor, Actor),
            (_, _, _) => throw new Exception(
                "Authorization must not run"));

        await Assert.ThrowsAsync<UnauthenticatedAccessException>(
            () => service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Missing_user_identity_is_rejected()
    {
        var service = Create(
            new TestUser(true, null, Actor),
            (_, _, _) => throw new Exception(
                "Authorization must not run"));

        await Assert.ThrowsAsync<UnauthenticatedAccessException>(
            () => service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Inconsistent_identity_is_rejected()
    {
        var service = Create(
            new TestUser(true, Guid.NewGuid(), Actor),
            (_, _, _) => throw new Exception(
                "Authorization must not run"));

        await Assert.ThrowsAsync<UnauthenticatedAccessException>(
            () => service.PrepareAsync(Project, default));
    }

    [Fact]
    public async Task Authorization_dependency_cancellation_propagates()
    {
        using var cancellation = new CancellationTokenSource();

        var service = Create(
            new TestUser(true, Actor, Actor),
            (_, _, token) =>
                Task.FromCanceled<ProjectAuthorizationResult>(
                    new CancellationToken(true)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.PrepareAsync(
                Project, cancellation.Token));
    }

    [Fact]
    public async Task Valid_identity_preserves_snapshot_version()
    {
        var snapshot = new ProjectAuthorizationSnapshot(
            Project, Actor, new AuthorizationVersion(27));

        var service = Create(
            new TestUser(true, Actor, Actor),
            (_, _, _) => Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Authorized,
                    snapshot)));

        var result = await service.PrepareAsync(Project, default);

        Assert.NotNull(result);
        Assert.Equal(27, result.Version.Value);
        Assert.Equal(Project, result.ProjectId);
        Assert.Equal(Actor, result.ActorId);
    }

    [Fact]
    public async Task Denial_never_returns_authorization_evidence()
    {
        var service = Create(
            new TestUser(true, Actor, Actor),
            (_, _, _) => Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Denied)));

        var result = await service.PrepareAsync(Project, default);

        Assert.Null(result);
    }

    private static IsolatedRequirementAuthorizationPreparation Create(
        ICurrentUser user,
        Func<Guid, Guid, CancellationToken,
            Task<ProjectAuthorizationResult>> handler) =>
        new(user, new TestAuthorization(handler));

    private sealed class TestUser(
        bool authenticated,
        Guid? userId,
        Guid requiredId) : ICurrentUser
    {
        public bool IsAuthenticated => authenticated;

        public Guid? UserId => userId;

        public IReadOnlySet<string> Roles { get; } =
            new HashSet<string>();

        public Guid GetRequiredUserId() => requiredId;
    }

    private sealed class TestAuthorization(
        Func<Guid, Guid, CancellationToken,
            Task<ProjectAuthorizationResult>> handler)
        : IProjectAuthorizationPort
    {
        public Task<ProjectAuthorizationResult> AuthorizeOwnerAsync(
            Guid projectId,
            Guid authenticatedActorId,
            CancellationToken cancellationToken) =>
            handler(
                projectId,
                authenticatedActorId,
                cancellationToken);
    }
}
