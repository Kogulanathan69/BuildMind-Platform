using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuildMind.API.Documentation;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Mutations;
using BuildMind.Application.Features.PlanEditor.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class M3RevisionHistorySwaggerTests
{
    [Fact]
    public async Task Development_document_exposes_history_and_only_completed_candidate_reject_mutation()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication("M3Swagger")
            .AddScheme<AuthenticationSchemeOptions, SwaggerAuthHandler>(
                "M3Swagger", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ICurrentUser, SwaggerCurrentUser>();
        builder.Services.AddSingleton<IPlanRevisionHistoryService, SwaggerHistoryService>();
        builder.Services.AddSingleton<IAtomicCandidateRejectService, SwaggerRejectService>();
        builder.AddBuildMindDevelopmentSwagger(bearerAuthenticationEnabled: true);

        await using var app = builder.Build();
        app.UseBuildMindDevelopmentSwagger();
        app.UseAuthentication();
        app.UseAuthorization();
        new CandidateRejectEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync(SwaggerConfiguration.DocumentPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        const string root = "/api/v1/projects/{projectId}/plans/{planId}";
        Assert.True(paths.GetProperty(root + "/versions").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(root + "/versions/{revisionId}").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(root + "/candidates/{candidateId}/reject")
            .TryGetProperty("post", out _));
        Assert.Equal(3, paths.EnumerateObject().Count());
        Assert.DoesNotContain(paths.EnumerateObject(), path =>
            path.Name.Contains("ai-edit", StringComparison.Ordinal) ||
            path.Name.EndsWith("/confirm", StringComparison.Ordinal) ||
            path.Name.EndsWith("/candidates", StringComparison.Ordinal) ||
            path.Name.EndsWith("/apply", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Development_document_exposes_only_authorized_history_routes()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication("M3Swagger")
            .AddScheme<AuthenticationSchemeOptions, SwaggerAuthHandler>(
                "M3Swagger", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ICurrentUser, SwaggerCurrentUser>();
        builder.Services.AddSingleton<IPlanRevisionHistoryService, SwaggerHistoryService>();
        builder.AddBuildMindDevelopmentSwagger(
            bearerAuthenticationEnabled: true);

        await using var app = builder.Build();
        app.UseBuildMindDevelopmentSwagger();
        app.UseAuthentication();
        app.UseAuthorization();
        new PlanRevisionHistoryEndpointModule()
            .MapEndpoints(app.MapGroup("/api/v1"));
        await app.StartAsync();

        using var client = app.GetTestClient();
        using var response = await client.GetAsync(
            SwaggerConfiguration.DocumentPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");

        const string root = "/api/v1/projects/{projectId}/plans/{planId}";
        Assert.True(paths.TryGetProperty(root + "/versions", out var list));
        Assert.True(list.TryGetProperty("get", out _));
        Assert.True(paths.TryGetProperty(
            root + "/versions/{revisionId}", out var exact));
        Assert.True(exact.TryGetProperty("get", out _));

        Assert.DoesNotContain(paths.EnumerateObject(), path =>
            path.Name.Contains("candidates", StringComparison.Ordinal) ||
            path.Name.Contains("ai-edit", StringComparison.Ordinal) ||
            path.Name.EndsWith("/confirm", StringComparison.Ordinal));
    }

    private sealed class SwaggerCurrentUser : ICurrentUser
    {
        private static readonly Guid Id = Guid.Parse("4d117a9b-4cb7-45fc-85c5-906df3a64bc4");

        public bool IsAuthenticated => true;
        public Guid? UserId => Id;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public Guid GetRequiredUserId() => Id;
    }

    private sealed class SwaggerHistoryService : IPlanRevisionHistoryService
    {
        public Task<PlanRevisionHistoryPageResult> ListAsync(
            PlanRevisionHistoryQuery query,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Swagger generation does not invoke the service.");

        public Task<PlanRevisionHistoryLookupResult> GetAsync(
            Guid projectId,
            Guid planId,
            Guid revisionId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Swagger generation does not invoke the service.");
    }

    private sealed class SwaggerRejectService : IAtomicCandidateRejectService
    {
        public Task<CandidateStateMutationResponse> RejectAsync(
            Guid projectId,
            Guid planId,
            Guid candidateId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("Swagger generation does not invoke the service.");
    }

    private sealed class SwaggerAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(
            options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())],
                Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(
                    new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
