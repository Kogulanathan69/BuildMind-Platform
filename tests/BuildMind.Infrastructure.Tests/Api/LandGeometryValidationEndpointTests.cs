using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using BuildMind.API.Endpoints.Land;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.Land.Contracts;
using BuildMind.Application.Features.Land.Services;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class LandGeometryValidationEndpointTests
{
    private static readonly Guid ActorId =
        Guid.Parse("82000000-0000-0000-0000-000000000001");

    private static readonly Guid ProjectId =
        Guid.Parse("82000000-0000-0000-0000-000000000002");

    private static string Route =>
        $"/api/v1/projects/{ProjectId}/land/validate";

    [Fact]
    public async Task Unauthenticated_request_returns_401_without_validation()
    {
        var ownership = new StubOwnershipGate();
        var validator = new StubGeometryValidator();

        await using var app = await Host(ownership, validator);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route, ValidRequest());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, ownership.Calls);
        Assert.Equal(0, validator.Calls);
    }

    [Fact]
    public async Task Non_owner_receives_404_without_geometry_validation()
    {
        var ownership = new StubOwnershipGate { OwnsProject = false };
        var validator = new StubGeometryValidator();

        await using var app = await Host(ownership, validator);
        using var client = AuthenticatedClient(app);

        using var response = await client.PostAsJsonAsync(
            Route, ValidRequest());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, ownership.Calls);
        Assert.Equal(0, validator.Calls);
    }

    [Fact]
    public async Task Owner_receives_geometry_validation_result()
    {
        var ownership = new StubOwnershipGate();
        var validator = new StubGeometryValidator();

        await using var app = await Host(ownership, validator);
        using var client = AuthenticatedClient(app);

        using var response = await client.PostAsJsonAsync(
            Route, ValidRequest());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(1, ownership.Calls);
        Assert.Equal(1, validator.Calls);

        var body = await response.Content.ReadFromJsonAsync<
            LandGeometryValidationResult>();

        Assert.NotNull(body);
        Assert.True(body.IsValid);
        Assert.Equal("EPSG:4326", body.SourceCrs);
        Assert.Equal("EPSG:32644", body.CalculationCrs);
        Assert.Equal(100, body.Measurements!.AreaM2);
    }

    private static LandGeometryValidationRequest ValidRequest() =>
        new(
            "EPSG:4326",
            "EPSG:32644",
            new IReadOnlyList<double>[]
            {
                new double[] { 79.8, 9.6 },
                new double[] { 79.8, 9.61 },
                new double[] { 79.81, 9.61 },
                new double[] { 79.8, 9.6 }
            },
            Array.Empty<IReadOnlyList<IReadOnlyList<double>>>());

    private static HttpClient AuthenticatedClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Land-Test-Auth", "yes");
        return client;
    }

    private static async Task<WebApplication> Host(
        StubOwnershipGate ownership,
        StubGeometryValidator validator)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Testing" });

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.Services
            .AddAuthentication("LandTest")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                "LandTest", _ => { });

        builder.Services.AddAuthorization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
        builder.Services.AddScoped<LandGeometryValidationService>();
        builder.Services.AddSingleton<IProjectOwnershipGate>(ownership);
        builder.Services.AddSingleton<ILandGeometryValidator>(validator);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();

        new LandEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));

        await app.StartAsync();
        return app;
    }

    private sealed class StubOwnershipGate : IProjectOwnershipGate
    {
        public bool OwnsProject { get; set; } = true;
        public int Calls { get; private set; }

        public Task<bool> OwnsProjectAsync(
            Guid projectId,
            Guid authenticatedUserId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(OwnsProject);
        }
    }

    private sealed class StubGeometryValidator : ILandGeometryValidator
    {
        public int Calls { get; private set; }

        public Task<LandGeometryValidationResult> ValidateAsync(
            LandGeometryValidationRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;

            return Task.FromResult(new LandGeometryValidationResult(
                true,
                request.SourceCrs,
                request.CalculationCrs,
                "EPSG:4326",
                new LandGeometryMeasurements(100, 40),
                null,
                null,
                null));
        }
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
            if (Request.Headers["X-Land-Test-Auth"] != "yes")
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, ActorId.ToString())],
                Scheme.Name);

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(
                    new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
