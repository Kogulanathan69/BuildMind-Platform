using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuildMind.API.Endpoints.Requirements;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace BuildMind.Infrastructure.Tests;

public sealed class RequirementsCatalogueEndpointTests
{
    private static readonly Guid ProjectId =
        Guid.Parse("60000000-0000-0000-0000-000000000006");

    private static readonly Guid OwnerId =
        Guid.Parse("70000000-0000-0000-0000-000000000007");

    private static string Route =>
        $"/api/v1/projects/{ProjectId}/requirements/catalogue";

    [Fact]
    public async Task OwnerRead_ReturnsFrontendCompatibleCatalogue()
    {
        var dependencies = new Dependencies("success");

        await using var app = await Host(dependencies);
        using var client = app.GetTestClient();

        client.DefaultRequestHeaders.Add("X-Catalogue-Test-Auth", "yes");

        using var response = await client.GetAsync(Route);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/json",
            response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var json = document.RootElement;

        Assert.Equal(9, json.EnumerateObject().Count());
        Assert.Equal("synthetic-policy",
            json.GetProperty("version").GetString());
        Assert.Equal("synthetic-schema",
            json.GetProperty("schemaVersion").GetString());

        var floors = json.GetProperty("floorCountBounds");
        Assert.Equal(1, floors.GetProperty("minimum").GetInt32());
        Assert.Equal(2, floors.GetProperty("maximum").GetInt32());

        var room = Assert.Single(
            json.GetProperty("rooms").EnumerateArray());

        Assert.Equal("ROOM_A",
            room.GetProperty("roomType").GetString());
        Assert.True(room.GetProperty("required").GetBoolean());

        var bounds = room.GetProperty("bounds");
        Assert.Equal(0, bounds.GetProperty("minimum").GetInt32());
        Assert.Equal(3, bounds.GetProperty("maximum").GetInt32());

        var space = Assert.Single(
            json.GetProperty("additionalSpaces").EnumerateArray());

        Assert.Equal("SYNTHETIC_SPACE",
            space.GetProperty("option").GetString());

        Assert.False(
            space.GetProperty("allowsOtherText").GetBoolean());

        Assert.Equal(JsonValueKind.Null,
            space.GetProperty("otherTextMaximumLength").ValueKind);

        var relationship = Assert.Single(
            json.GetProperty("relationships").EnumerateArray());

        Assert.Equal("NEAR",
            relationship.GetProperty("kind").GetString());

        Assert.False(
            relationship.GetProperty("directed").GetBoolean());

        Assert.False(
            relationship.GetProperty("allowsSelfReference").GetBoolean());

        Assert.Empty(
            json.GetProperty("designMethods").EnumerateArray());

        Assert.True(
            json.GetProperty("designMethodPolicyAvailable").GetBoolean());

        Assert.False(
            json.GetProperty("designMethodRequired").GetBoolean());

        Assert.Equal(2, dependencies.AuthorizationCalls);
        Assert.Equal(1, dependencies.CatalogueCalls);
    }

    [Theory]
    [InlineData("unauthenticated", 401, 0, 0)]
    [InlineData("invalid-id", 400, 0, 0)]
    [InlineData("empty-id", 400, 0, 0)]
    [InlineData("non-owner", 404, 1, 0)]
    [InlineData("missing-project", 404, 1, 0)]
    [InlineData("revoked", 404, 2, 1)]
    [InlineData("version-changed", 404, 2, 1)]
    [InlineData("unavailable", 503, 2, 1)]
    [InlineData("timeout", 504, 1, 1)]
    [InlineData("malformed", 500, 2, 1)]
    public async Task FailureResponses_AreSafe(
        string scenario,
        int expectedStatus,
        int expectedAuthorizationCalls,
        int expectedCatalogueCalls)
    {
        var dependencies = new Dependencies(scenario);

        await using var app = await Host(dependencies);
        using var client = app.GetTestClient();

        if (scenario != "unauthenticated")
            client.DefaultRequestHeaders.Add(
                "X-Catalogue-Test-Auth", "yes");

        if (scenario == "non-owner")
            client.DefaultRequestHeaders.Add(
                "X-Catalogue-Test-Subject",
                Guid.NewGuid().ToString());

        var route = scenario switch
        {
            "invalid-id" =>
                "/api/v1/projects/not-a-guid/requirements/catalogue",
            "empty-id" =>
                $"/api/v1/projects/{Guid.Empty}/requirements/catalogue",
            "missing-project" =>
                $"/api/v1/projects/{Guid.NewGuid()}/requirements/catalogue",
            _ => Route
        };

        using var response = await client.GetAsync(route);

        Assert.Equal(expectedStatus, (int)response.StatusCode);

        if (scenario != "unauthenticated")
            Assert.True(response.Headers.CacheControl?.NoStore);

        Assert.Equal("application/problem+json",
            response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(body);

        Assert.Equal(expectedStatus,
            document.RootElement.GetProperty("status").GetInt32());

        Assert.False(document.RootElement.TryGetProperty("rooms", out _));
        Assert.False(document.RootElement.TryGetProperty("version", out _));
        Assert.DoesNotContain("synthetic-policy", body);
        Assert.DoesNotContain("private dependency details", body);

        Assert.Equal(expectedAuthorizationCalls,
            dependencies.AuthorizationCalls);

        Assert.Equal(expectedCatalogueCalls,
            dependencies.CatalogueCalls);
    }

    private static async Task<WebApplication> Host(
        Dependencies dependencies)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Testing" });

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.Services.AddAuthentication("CatalogueTest")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                "CatalogueTest", _ => { });

        builder.Services.AddAuthorization();

        builder.Services.AddProblemDetails(
            options => options.CustomizeProblemDetails =
                ProblemDetailsDefaults.Apply);

        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

        builder.Services.ConfigureHttpJsonOptions(
            options => options.SerializerOptions.AllowDuplicateProperties = false);

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

        builder.Services.AddSingleton<IProjectAuthorizationPort>(dependencies);
        builder.Services.AddSingleton<IRequirementCatalogueProvider>(dependencies);

        builder.Services.AddScoped<RequirementsCatalogueReadService>();

        builder.Services.AddSingleton<
            IApiEndpointModule, RequirementsCatalogueEndpointModule>();

        var app = builder.Build();

        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapBuildMindApiV1();

        await app.StartAsync();

        return app;
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(
            options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers["X-Catalogue-Test-Auth"] != "yes")
                return Task.FromResult(AuthenticateResult.NoResult());

            var subject = Request.Headers["X-Catalogue-Test-Subject"]
                .FirstOrDefault() ?? OwnerId.ToString();

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, subject)],
                Scheme.Name);

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(
                    new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class Dependencies(string scenario)
        : IProjectAuthorizationPort, IRequirementCatalogueProvider
    {
        public int AuthorizationCalls { get; private set; }
        public int CatalogueCalls { get; private set; }

        public Task<ProjectAuthorizationResult> AuthorizeOwnerAsync(
            Guid projectId, Guid actorId, CancellationToken ct)
        {
            AuthorizationCalls++;

            if (projectId != ProjectId ||
                actorId != OwnerId ||
                (AuthorizationCalls == 2 && scenario == "revoked"))
            {
                return Task.FromResult(
                    new ProjectAuthorizationResult(
                        ProjectAuthorizationStatus.Denied));
            }

            if (AuthorizationCalls == 2 && scenario == "malformed")
                projectId = Guid.NewGuid();

            return Task.FromResult(
                new ProjectAuthorizationResult(
                    ProjectAuthorizationStatus.Authorized,
                    new(projectId, actorId,
                        new(AuthorizationCalls == 2 &&
                            scenario == "version-changed" ? 2 : 1))));
        }

        public Task<RequirementCatalogue?> GetForProjectAsync(
            Guid projectId, CancellationToken cancellationToken)
        {
            CatalogueCalls++;

            Assert.Equal(ProjectId, projectId);

            if (scenario == "timeout")
                throw new TimeoutException("private dependency details");

            if (scenario == "unavailable")
                return Task.FromResult<RequirementCatalogue?>(null);

            return Task.FromResult<RequirementCatalogue?>(
                new(
                    "synthetic-policy",
                    "synthetic-schema",
                    new(1, 2),
                    [new("ROOM_A", new(0, 3), true)],
                    [new("SYNTHETIC_SPACE", false, null)],
                    [new("NEAR", false, false)],
                    [],
                    false));
        }
    }
}
