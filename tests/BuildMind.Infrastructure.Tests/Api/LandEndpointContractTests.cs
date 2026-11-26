using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuildMind.API.Endpoints.Land;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.Land.Services;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class LandEndpointContractTests
{
    private static readonly Guid ActorId =
        Guid.Parse("81000000-0000-0000-0000-000000000001");

    private static readonly Guid ProjectId =
        Guid.Parse("81000000-0000-0000-0000-000000000002");

    private static readonly Guid RevisionId =
        Guid.Parse("81000000-0000-0000-0000-000000000003");

    private static string Route => $"/api/v1/projects/{ProjectId}/land";

    [Fact]
    public async Task Unauthenticated_request_returns_401_without_checking_ownership()
    {
        var ownership = new StubProjectOwnershipGate();
        var repository = new StubLandRevisionRepository();

        await using var app = await Host(ownership, repository);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(Route);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, ownership.Calls);
        Assert.Equal(0, repository.GetLatestCalls);
    }

    [Fact]
    public async Task Non_owner_receives_404_without_reading_land_revision()
    {
        var ownership = new StubProjectOwnershipGate { OwnsProject = false };
        var repository = new StubLandRevisionRepository
        {
            Latest = CreateRevision()
        };

        await using var app = await Host(ownership, repository);
        using var client = AuthenticatedClient(app);

        using var response = await client.GetAsync(Route);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, ownership.Calls);
        Assert.Equal(0, repository.GetLatestCalls);
    }

    [Fact]
    public async Task Owner_receives_latest_revision_and_no_store_cache_header()
    {
        var revision = CreateRevision();

        var ownership = new StubProjectOwnershipGate();
        var repository = new StubLandRevisionRepository
        {
            Latest = revision
        };

        await using var app = await Host(ownership, repository);
        using var client = AuthenticatedClient(app);

        using var response = await client.GetAsync(Route);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(1, ownership.Calls);
        Assert.Equal(1, repository.GetLatestCalls);
        Assert.Equal(ProjectId, ownership.LastProjectId);
        Assert.Equal(ActorId, ownership.LastUserId);

        using var body = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync());

        var json = body.RootElement;

        Assert.Equal(RevisionId, json.GetProperty("id").GetGuid());
        Assert.Equal(ProjectId, json.GetProperty("projectId").GetGuid());
        Assert.Equal(1, json.GetProperty("revisionNumber").GetInt64());
        Assert.Equal("land-v1", json.GetProperty("geometrySchemaVersion").GetString());
        Assert.Equal(revision.BoundaryGeometryJson,
            json.GetProperty("boundaryGeometryJson").GetString());
        Assert.Equal(revision.GeometryHash,
            json.GetProperty("geometryHash").GetString());
    }

    [Fact]
    public async Task Owner_receives_404_when_project_has_no_land_revision()
    {
        var ownership = new StubProjectOwnershipGate();
        var repository = new StubLandRevisionRepository();

        await using var app = await Host(ownership, repository);
        using var client = AuthenticatedClient(app);

        using var response = await client.GetAsync(Route);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, ownership.Calls);
        Assert.Equal(1, repository.GetLatestCalls);
    }

    private static LandRevision CreateRevision() =>
        LandRevision.Create(
            id: RevisionId,
            projectId: ProjectId,
            revisionNumber: 1,
            geometrySchemaVersion: "land-v1",
            boundaryGeometryJson:
                "{\"type\":\"Polygon\",\"coordinates\":[[[0,0],[10,0],[10,10],[0,10],[0,0]]]}",
            areaM2: 100,
            perimeterM: 40,
            createdAtUtc: DateTimeOffset.Parse("2026-11-25T10:00:00Z"));

    private static HttpClient AuthenticatedClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Land-Test-Auth", "yes");
        return client;
    }

    private static async Task<WebApplication> Host(
        StubProjectOwnershipGate ownership,
        StubLandRevisionRepository repository)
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
        builder.Services.AddScoped<LandRevisionService>();

        builder.Services.AddSingleton<IProjectRepository>(ownership);
        builder.Services.AddSingleton<ILandRevisionRepository>(repository);

        var app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();

        new LandEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));

        await app.StartAsync();
        return app;
    }

    private sealed class StubProjectOwnershipGate : IProjectOwnershipGate, IProjectRepository
    {
        public bool OwnsProject { get; set; } = true;
        public int Calls { get; private set; }
        public Guid LastProjectId { get; private set; }
        public Guid LastUserId { get; private set; }

        public Task<bool> OwnsProjectAsync(
            Guid projectId,
            Guid authenticatedUserId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Calls++;
            LastProjectId = projectId;
            LastUserId = authenticatedUserId;

            return Task.FromResult(OwnsProject);
        }

        public Task<Project?> GetByIdAsync(
            Guid id,
            CancellationToken cancellationToken) =>
            Task.FromResult<Project?>(id == ProjectId ? CreateProject() : null);

        public Task<Project?> GetByIdAndOwnerAsync(
            Guid id,
            Guid ownerId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            LastProjectId = id;
            LastUserId = ownerId;

            return Task.FromResult<Project?>(
                OwnsProject && id == ProjectId && ownerId == ActorId
                    ? CreateProject()
                    : null);
        }

        public Task<IReadOnlyList<Project>> GetByOwnerIdAsync(
            Guid ownerId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Project>>(
                OwnsProject && ownerId == ActorId
                    ? new[] { CreateProject() }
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

        private static Project CreateProject() =>
            Project.Restore(
                ProjectId,
                ActorId,
                "Land endpoint test",
                null,
                null,
                "Created",
                1,
                DateTimeOffset.UtcNow,
                null,
                1);
    }

    private sealed class StubLandRevisionRepository : ILandRevisionRepository
    {
        public LandRevision? Latest { get; set; }
        public int GetLatestCalls { get; private set; }

        public Task<LandRevision?> GetLatestAsync(
            Guid projectId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetLatestCalls++;

            return Task.FromResult(Latest);
        }

        public Task<LandRevision?> GetByIdAsync(
            Guid projectId,
            Guid revisionId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LandRevision?>(null);
        }

        public Task<LandRevision> AddAsync(
            LandRevision revision,
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException(
                "This endpoint test does not create land revisions.");
        }

        public Task<LandRevisionSaveResult> TrySaveAtomicallyAsync(
            Guid trustedActorId,
            long expectedAuthorizationVersion,
            Guid? expectedBaseRevisionId,
            LandRevision proposedRevision,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                new LandRevisionSaveResult(
                    LandRevisionSaveStatus.ProjectNotFound));
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers["X-Land-Test-Auth"] != "yes")
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, ActorId.ToString())],
                Scheme.Name);

            var ticket = new AuthenticationTicket(
                new ClaimsPrincipal(identity),
                Scheme.Name);

            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
