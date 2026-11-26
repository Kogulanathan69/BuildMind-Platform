using System.Text.Json;
using BuildMind.API;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Routing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Mutations;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure;
using BuildMind.Infrastructure.Tests.Identity;
using BuildMind.Infrastructure.Tests.Persistence;
using BuildMind.Infrastructure.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class PlanEditorDevelopmentIntegrationTests
{
    [Fact]
    public async Task Main_development_swagger_advertises_only_revision_history_routes()
    {
        await using var factory = M1ApiIntegrationTests.CreateFactory(
            new InMemoryM1Store(),
            settings => settings[PlanEditorFeatureRegistration.RevisionHistoryEnabledKey] = "true");
        using var client = factory.CreateClient();

        using var document = JsonDocument.Parse(
            await client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = document.RootElement.GetProperty("paths");
        var listRoute = "/api/v1/projects/{projectId}/plans/{planId}/versions";
        var exactRoute = listRoute + "/{revisionId}";

        Assert.True(paths.TryGetProperty(listRoute, out var list));
        Assert.True(paths.TryGetProperty(exactRoute, out var exact));
        Assert.True(list.GetProperty("get").TryGetProperty("security", out _));
        Assert.True(exact.GetProperty("get").TryGetProperty("security", out _));
        Assert.DoesNotContain(paths.EnumerateObject(), path =>
            path.Name.Contains("/candidates", StringComparison.Ordinal));
    }

    [Fact]
    public void Candidate_reject_requires_revision_history_to_remain_enabled()
    {
        var builder = Builder(
            "Development",
            enabled: false,
            databaseEnabled: true);

        builder.Configuration[
            PlanEditorFeatureRegistration.CandidateRejectEnabledKey
        ] = "true";

        var exception = Assert.Throws<InvalidOperationException>(
            () => builder.AddM3RevisionHistoryApi(
                m1AuthenticationEnabled: true));

        Assert.Contains(
            "Revision History",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain(builder.Services, IsM3Registration);
    }

    [Fact]
    public void Candidate_reject_gate_registers_only_atomic_reject_and_revision_reads()
    {
        var builder = Builder("Development", enabled: true, databaseEnabled: true);
        builder.Configuration[PlanEditorFeatureRegistration.CandidateRejectEnabledKey] = "true";

        Assert.True(builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));

        Assert.Single(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IAtomicPlanMutationPort) &&
            descriptor.ImplementationType == typeof(M3AtomicPlanMutationPort));
        Assert.Single(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IAtomicCandidateRejectService) &&
            descriptor.ImplementationType == typeof(AtomicCandidateRejectService));
        Assert.Single(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IApiEndpointModule) &&
            descriptor.ImplementationType == typeof(CandidateRejectEndpointModule));
        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ServiceType.Name is "ICandidatePreviewStore" or
                "ICandidatePreviewTransaction" or "ITrustedCandidateActionFacade");
    }

    [Fact]
    public void Disabled_gate_registers_nothing()
    {
        var builder = Builder("Development", enabled: false, databaseEnabled: true);

        Assert.False(builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));
        Assert.DoesNotContain(builder.Services, IsM3Registration);
    }

    [Fact]
    public void Enabled_gate_is_refused_outside_Development()
    {
        var builder = Builder("Production", enabled: true, databaseEnabled: true);

        var exception = Assert.Throws<InvalidOperationException>(
            () => builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));

        Assert.Contains("Development only", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(builder.Services, IsM3Registration);
    }

    [Fact]
    public void Candidate_reject_gate_is_refused_outside_Development_without_partial_registration()
    {
        var builder = Builder("Production", enabled: true, databaseEnabled: true);
        builder.Configuration[PlanEditorFeatureRegistration.CandidateRejectEnabledKey] = "true";

        var exception = Assert.Throws<InvalidOperationException>(
            () => builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));

        Assert.Contains("Development only", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(builder.Services, IsM3Registration);
    }

    [Theory]
    [InlineData(false, true, "authentication")]
    [InlineData(true, false, "database")]
    public void Enabled_gate_requires_security_and_database_dependencies(
        bool authenticationEnabled,
        bool databaseEnabled,
        string expectedDependency)
    {
        var builder = Builder("Development", enabled: true, databaseEnabled);

        var exception = Assert.Throws<InvalidOperationException>(
            () => builder.AddM3RevisionHistoryApi(authenticationEnabled));

        Assert.Contains(expectedDependency, exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(builder.Services, IsM3Registration);
    }

    [Fact]
    public void Enabled_gate_registers_one_real_read_graph_and_no_candidate_services()
    {
        var builder = Builder("Development", enabled: true, databaseEnabled: true);

        Assert.True(builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));

        Assert.Single(builder.Services, descriptor => descriptor.ServiceType == typeof(IProjectAuthorizationPort));
        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(IProjectAuthorizationPort)
            && descriptor.ImplementationType == typeof(ProjectOwnerAuthorizationPort));
        Assert.Single(builder.Services, descriptor => descriptor.ServiceType == typeof(IPlanRevisionHistoryQueryPort));
        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(IPlanRevisionHistoryQueryPort)
            && descriptor.ImplementationType == typeof(MySqlPlanRevisionHistoryQuery));
        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(IPlanRevisionHistoryService)
            && descriptor.ImplementationType == typeof(PlanRevisionHistoryService));
        Assert.Single(builder.Services, descriptor => descriptor.ServiceType == typeof(IApiEndpointModule)
            && descriptor.ImplementationType == typeof(PlanRevisionHistoryEndpointModule));

        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ServiceType.Name is "ICandidatePreviewStore" or "ICandidatePreviewTransaction"
            or "ITrustedCandidateActionFacade" or "IEditValidationApplicationFacade");
    }

    [Fact]
    public void Real_read_graph_resolves_without_opening_a_database_connection()
    {
        var builder = Builder("Development", enabled: true, databaseEnabled: true);
        Assert.True(builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));
        using var app = builder.Build();
        using var scope = app.Services.CreateScope();

        Assert.IsType<ProjectOwnerAuthorizationPort>(
            scope.ServiceProvider.GetRequiredService<IProjectAuthorizationPort>());
        Assert.IsType<MySqlPlanRevisionHistoryQuery>(
            scope.ServiceProvider.GetRequiredService<IPlanRevisionHistoryQueryPort>());
        Assert.IsType<PlanRevisionHistoryService>(
            scope.ServiceProvider.GetRequiredService<IPlanRevisionHistoryService>());
    }

    [Fact]
    public void Development_module_maps_only_the_two_revision_history_routes()
    {
        var builder = Builder("Development", enabled: true, databaseEnabled: true);
        Assert.True(builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));
        var app = builder.Build();

        app.MapBuildMindApiV1();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Where(route => route is not null)
            .ToArray();

        Assert.Contains("/api/v1/projects/{projectId}/plans/{planId}/versions", routes);
        Assert.Contains("/api/v1/projects/{projectId}/plans/{planId}/versions/{revisionId}", routes);
        Assert.DoesNotContain(routes, route => route!.Contains("/candidates", StringComparison.Ordinal));
        Assert.Equal(2, routes.Length);
    }

    [Fact]
    public void Candidate_reject_module_maps_exactly_three_m3_routes()
    {
        var builder = Builder("Development", enabled: true, databaseEnabled: true);
        builder.Configuration[PlanEditorFeatureRegistration.CandidateRejectEnabledKey] = "true";
        Assert.True(builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));
        var app = builder.Build();

        app.MapBuildMindApiV1();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Where(route => route is not null)
            .ToArray();

        Assert.Contains("/api/v1/projects/{projectId}/plans/{planId}/versions", routes);
        Assert.Contains("/api/v1/projects/{projectId}/plans/{planId}/versions/{revisionId}", routes);
        Assert.Contains("/api/v1/projects/{projectId}/plans/{planId}/candidates/{candidateId}/reject", routes);
        Assert.Equal(3, routes.Length);
    }

    [Fact]
    public void Competing_authorization_adapter_is_refused()
    {
        var builder = Builder("Development", enabled: true, databaseEnabled: true);
        builder.Services.AddScoped<IProjectAuthorizationPort, ProjectAuthorizationReader>();

        var exception = Assert.Throws<InvalidOperationException>(
            () => builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));

        Assert.Contains(nameof(IProjectAuthorizationPort), exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IPlanRevisionHistoryQueryPort));
    }

    private static WebApplicationBuilder Builder(
        string environment,
        bool enabled,
        bool databaseEnabled)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PlanEditorFeatureRegistration.RevisionHistoryEnabledKey] = enabled.ToString(),
            ["Database:Enabled"] = databaseEnabled.ToString(),
            ["ConnectionStrings:BuildMind"] = DatabaseOptionsTests.ValidConnection,
        });
        builder.Services
            .AddInfrastructure(builder.Configuration)
            .AddBuildMindApiInfrastructure(builder.Configuration);
        return builder;
    }

    private static bool IsM3Registration(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IProjectAuthorizationPort)
        || descriptor.ServiceType == typeof(IPlanRevisionHistoryQueryPort)
        || descriptor.ServiceType == typeof(IPlanRevisionHistoryService)
        || descriptor.ServiceType == typeof(IAtomicPlanMutationPort)
        || descriptor.ServiceType == typeof(IAtomicCandidateRejectService)
        || descriptor.ImplementationType == typeof(PlanRevisionHistoryEndpointModule)
        || descriptor.ImplementationType == typeof(CandidateRejectEndpointModule);
}
