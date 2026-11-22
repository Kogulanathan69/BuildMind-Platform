using System.Data.Common;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Errors;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Connections;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MySql.Data.MySqlClient;

namespace BuildMind.Persistence.IntegrationTests;

/// <summary>
/// Test-only HTTP composition over M4's real MySQL read adapters. These tests require the guarded,
/// disposable environment described in README.md and never register Plan Editor in production.
/// </summary>
public sealed class RevisionHistoryHttpMySqlTests
{
    [Fact]
    public async Task RH_MYSQL_HTTP_01_authorized_list_returns_bounded_metadata_without_geometry()
    {
        await using var scenario = await Scenario.CreateAsync();
        var first = await scenario.AppendAsync(1);
        var second = await scenario.AppendAsync(2);
        await using var host = await scenario.CreateHostAsync();

        using var response = await host.Client.GetAsync(scenario.HistoryRoute + "?pageSize=2");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { second.RevisionId, first.RevisionId },
            json["revisions"]!.AsArray().Select(item => item!["revisionId"]!.GetValue<Guid>()));
        Assert.Null(json["nextCursor"]);
        Assert.DoesNotContain("\"geometry\":", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("geometryJson", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_02_exact_lookup_returns_matching_geometry_hash_and_validation()
    {
        await using var scenario = await Scenario.CreateAsync();
        var revision = await scenario.AppendAsync(1);
        await using var host = await scenario.CreateHostAsync();

        using var response = await host.Client.GetAsync(scenario.RevisionRoute(revision.RevisionId));
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(revision.RevisionId, json["revisionId"]!.GetValue<Guid>());
        Assert.Equal(revision.GeometryHash, json["geometryHash"]!.GetValue<string>());
        Assert.Equal(revision.ProjectId, json["geometry"]!["projectId"]!.GetValue<Guid>());
        Assert.Equal(revision.Validation.ValidationId, json["validation"]!["validationId"]!.GetValue<Guid>());
        Assert.Equal(revision.Validation.RegulatoryEvidenceStatus,
            json["validation"]!["regulatoryEvidenceStatus"]!.GetValue<string>());
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_03_cross_owner_access_is_safe_not_found()
    {
        await using var scenario = await Scenario.CreateAsync();
        await scenario.AppendAsync(1);
        await using var host = await scenario.CreateHostAsync(scenario.OutsiderId);

        using var response = await host.Client.GetAsync(scenario.HistoryRoute);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertNoProtectedPayload(body);
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_04_cross_plan_and_cross_project_revision_ids_are_not_retrievable()
    {
        await using var scenario = await Scenario.CreateAsync();
        var primary = await scenario.AppendAsync(1);
        var foreignPlanRevision = await scenario.AppendAsync(1, scenario.ProjectId, scenario.OtherPlanId);
        var foreignProjectRevision = await scenario.AppendAsync(1, scenario.OtherProjectId, scenario.OtherProjectPlanId);
        await using var host = await scenario.CreateHostAsync();

        using var crossPlan = await host.Client.GetAsync(scenario.RevisionRoute(foreignPlanRevision.RevisionId));
        using var crossProject = await host.Client.GetAsync(
            scenario.RevisionRoute(primary.RevisionId, scenario.OtherProjectId, scenario.OtherProjectPlanId));
        using var inverse = await host.Client.GetAsync(
            scenario.RevisionRoute(foreignProjectRevision.RevisionId));

        Assert.Equal(HttpStatusCode.NotFound, crossPlan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, crossProject.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, inverse.StatusCode);
        AssertNoProtectedPayload(await crossPlan.Content.ReadAsStringAsync());
        AssertNoProtectedPayload(await crossProject.Content.ReadAsStringAsync());
        AssertNoProtectedPayload(await inverse.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_05_authorization_version_advance_between_checks_rejects_stale_read()
    {
        await using var scenario = await Scenario.CreateAsync();
        await scenario.AppendAsync(1);
        await using var host = await scenario.CreateHostAsync(afterRead: async () =>
        {
            await using var writer = scenario.CreateContext();
            await using var transaction = await writer.Database.BeginTransactionAsync();
            var store = new ProjectAuthorizationVersionStore(writer);
            Assert.Equal(2, await store.TryIncrementAsync(scenario.ProjectId, 1, default));
            await transaction.CommitAsync();
        });

        using var response = await host.Client.GetAsync(scenario.HistoryRoute);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertNoProtectedPayload(body);
        Assert.Equal(2, await scenario.AuthorizationVersionAsync());
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_06_atomic_owner_revocation_and_version_advance_rejects_read()
    {
        await using var scenario = await Scenario.CreateAsync();
        await scenario.AppendAsync(1);
        await using var host = await scenario.CreateHostAsync(afterRead: async () =>
        {
            await using var writer = scenario.CreateContext();
            await using var transaction = await writer.Database.BeginTransactionAsync();
            var changed = await writer.Set<ProjectRecord>()
                .Where(project => project.Id == scenario.ProjectId && project.OwnerId == scenario.OwnerId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(project => project.OwnerId, scenario.OutsiderId));
            var version = await new ProjectAuthorizationVersionStore(writer)
                .TryIncrementAsync(scenario.ProjectId, 1, default);
            Assert.Equal(1, changed);
            Assert.Equal(2, version);
            await transaction.CommitAsync();
        });

        using var response = await host.Client.GetAsync(scenario.HistoryRoute);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertNoProtectedPayload(body);
        Assert.Equal((scenario.OutsiderId, 2L), await scenario.AuthorizationStateAsync());
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_07_cursor_remains_anchored_after_atomic_head_advance()
    {
        await using var scenario = await Scenario.CreateAsync();
        await scenario.AppendAsync(1);
        var second = await scenario.AppendAsync(2);
        var third = await scenario.AppendAsync(3);
        await using var host = await scenario.CreateHostAsync();

        using var firstResponse = await host.Client.GetAsync(scenario.HistoryRoute + "?pageSize=1");
        var first = JsonNode.Parse(await firstResponse.Content.ReadAsStringAsync())!;
        var cursor = first["nextCursor"]!.GetValue<string>();
        var fourth = await scenario.AppendAsync(4);
        using var continuationResponse = await host.Client.GetAsync(
            scenario.HistoryRoute + "?pageSize=1&cursor=" + Uri.EscapeDataString(cursor));
        using var freshResponse = await host.Client.GetAsync(scenario.HistoryRoute + "?pageSize=1");
        var continuation = JsonNode.Parse(await continuationResponse.Content.ReadAsStringAsync())!;
        var fresh = JsonNode.Parse(await freshResponse.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, continuationResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, freshResponse.StatusCode);
        Assert.Equal(third.RevisionId, first["revisions"]![0]!["revisionId"]!.GetValue<Guid>());
        Assert.Equal(second.RevisionId, continuation["revisions"]![0]!["revisionId"]!.GetValue<Guid>());
        Assert.Equal(fourth.RevisionId, fresh["revisions"]![0]!["revisionId"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_08_authorization_reader_unavailable_maps_to_503()
    {
        await using var scenario = await Scenario.CreateAsync();
        var unavailable = new MySqlConnectionStringBuilder(scenario.ConnectionString)
        {
            Port = 1,
            ConnectionTimeout = 1,
            Pooling = false,
        };
        await using var host = await scenario.CreateHostAsync(connectionString: unavailable.ConnectionString);

        using var response = await host.Client.GetAsync(scenario.HistoryRoute);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        AssertNoProtectedPayload(body);
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_09_command_timeout_classification_maps_to_504()
    {
        await using var scenario = await Scenario.CreateAsync();
        var interceptor = new CommandTimeoutInterceptor();
        await using var host = await scenario.CreateHostAsync(interceptor: interceptor);

        using var requestLimit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var response = await host.Client.GetAsync(scenario.HistoryRoute, requestLimit.Token);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal(1, interceptor.InjectionCount);
        Assert.False(requestLimit.IsCancellationRequested);
        AssertNoProtectedPayload(body);
        // MySQL lock-wait timeout 1205 is intentionally classified as unavailable/503, not command timeout/504.
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_10_caller_cancellation_reaches_real_EF_history_query()
    {
        await using var scenario = await Scenario.CreateAsync();
        await scenario.AppendAsync(1);
        var interceptor = new CancellationProbeInterceptor();
        await using var host = await scenario.CreateHostAsync(interceptor: interceptor);
        using var cancellation = new CancellationTokenSource();

        var request = host.Client.GetAsync(scenario.HistoryRoute, cancellation.Token);
        await interceptor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await request.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(interceptor.CancellationObserved);
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_11_non_positive_authorization_version_fails_closed()
    {
        await using var scenario = await Scenario.CreateAsync();
        await scenario.AppendAsync(1);
        await using (var writer = scenario.CreateContext())
        {
            await writer.Set<ProjectRecord>().Where(project => project.Id == scenario.ProjectId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(project => project.AuthorizationVersion, 0));
        }
        await using var host = await scenario.CreateHostAsync();

        using var response = await host.Client.GetAsync(scenario.HistoryRoute);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertNoProtectedPayload(body);
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_12_failure_problem_exposes_no_protected_revision_data()
    {
        await using var scenario = await Scenario.CreateAsync();
        var revision = await scenario.AppendAsync(1);
        await using var host = await scenario.CreateHostAsync(scenario.OutsiderId);

        using var response = await host.Client.GetAsync(scenario.RevisionRoute(revision.RevisionId));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertNoProtectedPayload(body);
        Assert.DoesNotContain(scenario.OwnerId.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(revision.RevisionId.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_13_disposable_database_is_removed_by_failure_cleanup()
    {
        var database = await DisposableMySqlDatabase.CreateAsync();
        var name = database.Name;
        try
        {
            await using var context = BuildMindMigrationTests.CreateContext(database.ConnectionString);
            await context.Database.MigrateAsync();
            throw new SyntheticTestFailureException();
        }
        catch (SyntheticTestFailureException)
        {
            // Simulates a failing test body; cleanup remains in the finally path.
        }
        finally
        {
            await database.DisposeAsync();
        }

        Assert.False(await DatabaseExistsAsync(name));
    }

    private static void AssertNoProtectedPayload(string body)
    {
        foreach (var marker in new[]
                 {
                     "geometry", "geometryHash", "validation", "landRevisionId", "requirementsRevisionId",
                     "revisionId", "revisions", "createdBy", "ownerId"
                 })
            Assert.DoesNotContain(marker, body, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> DatabaseExistsAsync(string name)
    {
        var builder = new MySqlConnectionStringBuilder(
            IntegrationEnvironment.Require(IntegrationEnvironment.TestConnectionVariable))
        {
            Database = string.Empty,
        };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await MySqlConnectionOpenGate.OpenAsync(connection);
        await using var command = new MySqlCommand(
            "SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = @name;", connection);
        command.Parameters.AddWithValue("@name", name);
        return Convert.ToInt64(await command.ExecuteScalarAsync()) != 0;
    }

    private sealed class Scenario : IAsyncDisposable
    {
        private readonly DisposableMySqlDatabase database;

        private Scenario(DisposableMySqlDatabase database)
        {
            this.database = database;
            OwnerId = Guid.NewGuid();
            OutsiderId = Guid.NewGuid();
            ProjectId = Guid.NewGuid();
            PlanId = Guid.NewGuid();
            OtherPlanId = Guid.NewGuid();
            OtherProjectId = Guid.NewGuid();
            OtherProjectPlanId = Guid.NewGuid();
        }

        public Guid OwnerId { get; }
        public Guid OutsiderId { get; }
        public Guid ProjectId { get; }
        public Guid PlanId { get; }
        public Guid OtherPlanId { get; }
        public Guid OtherProjectId { get; }
        public Guid OtherProjectPlanId { get; }
        public string ConnectionString => database.ConnectionString;
        public string HistoryRoute => HistoryRouteFor(ProjectId, PlanId);

        public static async Task<Scenario> CreateAsync()
        {
            var database = await DisposableMySqlDatabase.CreateAsync();
            var scenario = new Scenario(database);
            try
            {
                await using var context = scenario.CreateContext();
                await context.Database.MigrateAsync();
                await scenario.SeedAsync(context);
                return scenario;
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        public BuildMindDbContext CreateContext() => BuildMindMigrationTests.CreateContext(ConnectionString);

        public string RevisionRoute(Guid revisionId, Guid? projectId = null, Guid? planId = null) =>
            HistoryRouteFor(projectId ?? ProjectId, planId ?? PlanId) + "/" + revisionId;

        public async Task<PlanRevisionSnapshot> AppendAsync(
            long version, Guid? projectId = null, Guid? planId = null)
        {
            var project = projectId ?? ProjectId;
            var plan = planId ?? PlanId;
            await using var context = CreateContext();
            await using var transaction = await context.Database.BeginTransactionAsync();
            var row = await context.Set<PlanRecord>().SingleAsync(item => item.ProjectId == project && item.PlanId == plan);
            var geometry = Geometry(project, plan);
            var geometryJson = " \r\n" + JsonSerializer.Serialize(geometry, PlanEditorJson.StrictOptions);
            var hash = PlanRevisionService.ComputeGeometryHash(geometryJson);
            var created = new DateTimeOffset(2026, 11, 22, 0, 0, 0, TimeSpan.Zero).AddMinutes(version);
            var revision = new PlanRevisionSnapshot(
                Guid.NewGuid(), plan, project, row.HeadRevisionId, version, geometry.SchemaVersion,
                geometryJson, hash, geometry.LandRevisionId, geometry.RequirementsRevisionId,
                new PlanValidationReferenceDto
                {
                    ValidationId = Guid.NewGuid(),
                    ValidatorVersion = "m3-real-mysql-http/1",
                    GeometryHash = hash,
                    GeometryValid = true,
                    RequirementsMatch = true,
                    RegulatoryEvidenceStatus = "SYNTHETIC_TEST_EVIDENCE",
                    HasBlockingIssues = false,
                    ValidatedAtUtc = created,
                },
                Guid.NewGuid(), OwnerId, created, $"Synthetic revision {version}");
            context.Add(PlanRevisionMapper.ToRecord(revision));
            await context.SaveChangesAsync();
            row.HeadRevisionId = revision.RevisionId;
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            return revision;
        }

        public async Task<long> AuthorizationVersionAsync()
        {
            await using var context = CreateContext();
            return await context.Set<ProjectRecord>().Where(project => project.Id == ProjectId)
                .Select(project => project.AuthorizationVersion).SingleAsync();
        }

        public async Task<(Guid OwnerId, long Version)> AuthorizationStateAsync()
        {
            await using var context = CreateContext();
            var state = await context.Set<ProjectRecord>().Where(project => project.Id == ProjectId)
                .Select(project => new { project.OwnerId, project.AuthorizationVersion }).SingleAsync();
            return (state.OwnerId, state.AuthorizationVersion);
        }

        public async Task<TestHost> CreateHostAsync(
            Guid? actorId = null,
            Func<Task>? afterRead = null,
            DbCommandInterceptor? interceptor = null,
            string? connectionString = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(new TestActor(actorId ?? OwnerId));
            builder.Services.AddAuthentication("M3MySql")
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("M3MySql", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = ProblemDetailsDefaults.Apply);
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
            builder.Services.AddDbContext<BuildMindDbContext>(options =>
            {
                MySqlContextOptions.Apply(options, connectionString ?? ConnectionString, 5);
                if (interceptor is not null)
                    options.AddInterceptors(interceptor);
            });
            builder.Services.AddScoped<ProjectAuthorizationReader>();
            builder.Services.AddScoped<IProjectAuthorizationPort>(provider =>
                provider.GetRequiredService<ProjectAuthorizationReader>());
            builder.Services.AddScoped<MySqlPlanRevisionHistoryQuery>();
            builder.Services.AddScoped<IPlanRevisionHistoryQueryPort>(provider =>
            {
                var inner = provider.GetRequiredService<MySqlPlanRevisionHistoryQuery>();
                return afterRead is null ? inner : new AfterReadHistoryPort(inner, afterRead);
            });
            builder.Services.AddScoped<IPlanRevisionHistoryService, PlanRevisionHistoryService>();

            var app = builder.Build();
            app.UseStatusCodePages();
            app.UseAuthentication();
            app.UseAuthorization();
            new PlanEditorEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));
            await app.StartAsync();
            var client = app.GetTestClient();
            client.DefaultRequestHeaders.Add("X-M3-Integration-Auth", "yes");
            return new TestHost(app, client);
        }

        public ValueTask DisposeAsync() => database.DisposeAsync();

        private async Task SeedAsync(BuildMindDbContext context)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, email, normalized_email, password_hash, is_active, created_at_utc)
                VALUES ({OwnerId}, 'm3-owner@example.invalid', 'M3-OWNER@EXAMPLE.INVALID', 'synthetic', 1, UTC_TIMESTAMP(6));
                """);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users (id, email, normalized_email, password_hash, is_active, created_at_utc)
                VALUES ({OutsiderId}, 'm3-outsider@example.invalid', 'M3-OUTSIDER@EXAMPLE.INVALID', 'synthetic', 1, UTC_TIMESTAMP(6));
                """);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO projects (id, owner_id, name, status, revision, authorization_version, created_at_utc)
                VALUES ({ProjectId}, {OwnerId}, 'M3 HTTP primary', 'Created', 1, 1, UTC_TIMESTAMP(6));
                """);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO projects (id, owner_id, name, status, revision, authorization_version, created_at_utc)
                VALUES ({OtherProjectId}, {OwnerId}, 'M3 HTTP foreign', 'Created', 1, 1, UTC_TIMESTAMP(6));
                """);
            context.AddRange(
                new PlanRecord { ProjectId = ProjectId, PlanId = PlanId },
                new PlanRecord { ProjectId = ProjectId, PlanId = OtherPlanId },
                new PlanRecord { ProjectId = OtherProjectId, PlanId = OtherProjectPlanId });
            await context.SaveChangesAsync();
        }

        private static PlanGeometryDto Geometry(Guid projectId, Guid planId) => new()
        {
            SchemaVersion = GeometrySchemaInfo.DraftVersion,
            ProjectId = projectId,
            PlanId = planId,
            LandRevisionId = Guid.NewGuid(),
            RequirementsRevisionId = Guid.NewGuid(),
            CoordinateSystem = new CoordinateSystemDto
            {
                Type = "localCartesian",
                Unit = "m",
                Origin = new CoordinatePointDto { X = 0, Y = 0 },
                XDirection = "right",
                YDirection = "up",
            },
            Floors = [new FloorDto { Id = Guid.NewGuid(), Level = 0, Rooms = [], Walls = [], Openings = [] }],
        };

        private static string HistoryRouteFor(Guid projectId, Guid planId) =>
            $"/api/v1/projects/{projectId}/plans/{planId}/versions";
    }

    private sealed class TestHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class AfterReadHistoryPort(IPlanRevisionHistoryQueryPort inner, Func<Task> afterRead)
        : IPlanRevisionHistoryQueryPort
    {
        private int invoked;

        public async Task<PlanRevisionHistorySourcePage> ReadPageAsync(
            Guid projectId, Guid planId, PlanRevisionHistoryCursor? cursor, int pageSize,
            CancellationToken cancellationToken)
        {
            var page = await inner.ReadPageAsync(projectId, planId, cursor, pageSize, cancellationToken);
            await InvokeOnceAsync();
            return page;
        }

        public async Task<PlanRevisionHistorySourceRevision> ReadRevisionAsync(
            Guid projectId, Guid planId, Guid revisionId, CancellationToken cancellationToken)
        {
            var revision = await inner.ReadRevisionAsync(projectId, planId, revisionId, cancellationToken);
            await InvokeOnceAsync();
            return revision;
        }

        private Task InvokeOnceAsync() => Interlocked.Exchange(ref invoked, 1) == 0
            ? afterRead()
            : Task.CompletedTask;
    }

    private sealed class CommandTimeoutInterceptor : DbCommandInterceptor
    {
        private int injected;

        public int InjectionCount => Volatile.Read(ref injected);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM `projects`", StringComparison.OrdinalIgnoreCase) &&
                Interlocked.CompareExchange(ref injected, 1, 0) == 0)
            {
                // Execute a real bounded MySQL command. It cannot complete before CommandTimeout, so the provider
                // supplies the timeout exception consumed by the production classifier. This is not error 1205.
                command.CommandTimeout = 1;
                command.CommandText = "SELECT SLEEP(5);";
                command.Parameters.Clear();
            }

            return new(result);
        }
    }

    private sealed class CancellationProbeInterceptor : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CancellationObserved { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("FROM `plans`", StringComparison.OrdinalIgnoreCase))
                return result;

            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved = true;
                throw;
            }

            return result;
        }
    }

    private sealed record TestActor(Guid Id);

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        TestActor actor)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers["X-M3-Integration-Auth"] != "yes")
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString())],
                Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class SyntheticTestFailureException : Exception;
}
