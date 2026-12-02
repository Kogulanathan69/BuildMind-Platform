using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Services;

namespace BuildMind.Requirements.Tests.Services;

public sealed class RequirementsCatalogueReadServiceTests
{
    [Theory]
    [InlineData("success", RequirementsOperationStatus.Success)]
    [InlineData("unauthenticated", RequirementsOperationStatus.Unauthenticated)]
    [InlineData("empty-actor", RequirementsOperationStatus.Unauthenticated)]
    [InlineData("wrong-identity", RequirementsOperationStatus.Unauthenticated)]
    [InlineData("denied", RequirementsOperationStatus.NotFound)]
    [InlineData("revoked", RequirementsOperationStatus.NotFound)]
    [InlineData("version-changed", RequirementsOperationStatus.NotFound)]
    [InlineData("wrong-project", RequirementsOperationStatus.InvalidDependencyResponse)]
    [InlineData("wrong-actor", RequirementsOperationStatus.InvalidDependencyResponse)]
    [InlineData("null-authorization", RequirementsOperationStatus.InvalidDependencyResponse)]
    [InlineData("missing-catalogue", RequirementsOperationStatus.DependencyUnavailable)]
    [InlineData("timeout", RequirementsOperationStatus.DependencyTimeout)]
    [InlineData("dependency-cancel", RequirementsOperationStatus.DependencyUnavailable)]
    [InlineData("unavailable", RequirementsOperationStatus.DependencyUnavailable)]
    [InlineData("malformed", RequirementsOperationStatus.InvalidDependencyResponse)]
    public async Task CatalogueRead_FailsClosed(
        string scenario,
        RequirementsOperationStatus expected)
    {
        var setup = new RequirementsApplicationServiceTests.Setup();

        if (scenario == "unauthenticated")
            setup.User.Authenticated = false;

        if (scenario == "empty-actor")
            setup.User.RequiredId = Guid.Empty;

        if (scenario == "wrong-identity")
            setup.User.RequiredId = Guid.NewGuid();

        if (scenario == "missing-catalogue")
            setup.Catalogues.Policy = null;

        setup.Catalogues.Failure = scenario switch
        {
            "timeout" => new TimeoutException(),
            "dependency-cancel" => new OperationCanceledException(),
            "unavailable" => new DependencyFailureException(
                "synthetic", DependencyFailureKind.Unavailable),
            "malformed" => new DependencyFailureException(
                "synthetic", DependencyFailureKind.MalformedResponse),
            _ => null
        };

        var calls = 0;

        var authorization = new Authorization((project, actor) =>
        {
            calls++;

            Assert.Equal(setup.Project.Id, project);
            Assert.Equal(setup.User.Id, actor);
            Assert.Equal(calls - 1, setup.Catalogues.Calls);

            if (scenario == "denied" ||
                (calls == 2 && scenario == "revoked"))
                return new(ProjectAuthorizationStatus.Denied);

            if (calls == 2)
            {
                if (scenario == "wrong-project")
                    project = Guid.NewGuid();

                if (scenario == "wrong-actor")
                    actor = Guid.NewGuid();

                if (scenario == "null-authorization")
                    return null!;
            }

            return new(
                ProjectAuthorizationStatus.Authorized,
                new(project, actor,
                    new(calls == 2 && scenario == "version-changed" ? 2 : 1)));
        });

        var service = new RequirementsCatalogueReadService(
            setup.User, setup.Catalogues, authorization);

        var result = await service.GetAsync(
            setup.Project.Id, default);

        Assert.Equal(expected, result.Status);

        if (expected == RequirementsOperationStatus.Success)
            Assert.Same(setup.Catalogues.Policy, result.Catalogue);
        else
            Assert.Null(result.Catalogue);

        var expectedReads = scenario switch
        {
            "unauthenticated" or "empty-actor" or "wrong-identity" or "denied" => 0,
            _ => 1
        };

        var expectedAuthorizationCalls = scenario switch
        {
            "unauthenticated" or "empty-actor" or "wrong-identity" => 0,
            "denied" or "timeout" or "dependency-cancel" or "unavailable" or "malformed" => 1,
            _ => 2
        };

        Assert.Equal(expectedReads, setup.Catalogues.Calls);
        Assert.Equal(expectedAuthorizationCalls, calls);

        if (expectedReads == 1)
            Assert.Equal(setup.Project.Id, setup.Catalogues.ProjectId);

        Assert.Equal(0, setup.Store.Reads);
        Assert.Equal(0, setup.Store.Writes);
    }

    [Theory]
    [InlineData("before-read")]
    [InlineData("during-authorization")]
    [InlineData("during-catalogue")]
    [InlineData("final-authorization")]
    public async Task CallerCancellation_Propagates(string stage)
    {
        var setup = new RequirementsApplicationServiceTests.Setup();
        using var source = new CancellationTokenSource();

        var calls = 0;

        var authorization = new Authorization((project, actor) =>
        {
            calls++;

            if ((calls == 1 && stage == "during-authorization") ||
                (calls == 2 && stage == "final-authorization"))
                source.Cancel();

            return new(ProjectAuthorizationStatus.Authorized,
                new(project, actor, new(1)));
        });

        if (stage == "before-read")
            source.Cancel();

        if (stage == "during-catalogue")
            setup.Catalogues.Callback = source.Cancel;

        var service = new RequirementsCatalogueReadService(
            setup.User, setup.Catalogues, authorization);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetAsync(setup.Project.Id, source.Token));

        Assert.Equal(stage == "before-read" ? 0 :
            stage == "final-authorization" ? 2 : 1, calls);

        Assert.Equal(stage is "during-catalogue" or "final-authorization"
            ? 1 : 0, setup.Catalogues.Calls);

        Assert.Equal(0, setup.Store.Writes);
    }

    [Fact]
    public async Task EmptyProject_IsRejectedBeforeProtectedAccess()
    {
        var setup = new RequirementsApplicationServiceTests.Setup();

        var authorization = new Authorization((_, _) =>
            throw new InvalidOperationException("Unexpected authorization call"));

        var service = new RequirementsCatalogueReadService(
            setup.User, setup.Catalogues, authorization);

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.GetAsync(Guid.Empty, default));

        setup.AssertNoProtectedAccess();
    }

    private sealed class Authorization(
        Func<Guid, Guid, ProjectAuthorizationResult> read)
        : IProjectAuthorizationPort
    {
        public Task<ProjectAuthorizationResult> AuthorizeOwnerAsync(
            Guid projectId, Guid actorId, CancellationToken ct) =>
            Task.FromResult(read(projectId, actorId));
    }
}
