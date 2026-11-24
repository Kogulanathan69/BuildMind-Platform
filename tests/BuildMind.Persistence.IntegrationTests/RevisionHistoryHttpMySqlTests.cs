using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Errors;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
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
    private static readonly TimeSpan HttpCancellationLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HttpHardLimit = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan HttpCancellationObservationLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CleanupHardLimit = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task RH_MYSQL_HTTP_01_authorized_list_returns_bounded_metadata_without_geometry()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            var first = await scenario.AppendAsync(1);
            var second = await scenario.AppendAsync(2);
            var host = cleanup.Register("host", await scenario.CreateHostAsync());

            using var response = await GetBoundedAsync(host.Client, scenario.HistoryRoute + "?pageSize=2", "RH-01");
            var body = await response.Content.ReadAsStringAsync();
            var json = JsonNode.Parse(body)!;

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new[] { second.RevisionId, first.RevisionId },
                json["revisions"]!.AsArray().Select(item => item!["revisionId"]!.GetValue<Guid>()));
            Assert.Null(json["nextCursor"]);
            Assert.DoesNotContain("\"geometry\":", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("geometryJson", body, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_02_exact_lookup_returns_matching_geometry_hash_and_validation()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            var revision = await scenario.AppendAsync(1);
            var host = cleanup.Register("host", await scenario.CreateHostAsync());

            using var response = await GetBoundedAsync(
                host.Client, scenario.RevisionRoute(revision.RevisionId), "RH-02");
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(revision.RevisionId, json["revisionId"]!.GetValue<Guid>());
            Assert.Equal(revision.GeometryHash, json["geometryHash"]!.GetValue<string>());
            Assert.Equal(revision.ProjectId, json["geometry"]!["projectId"]!.GetValue<Guid>());
            Assert.Equal(revision.Validation.ValidationId, json["validation"]!["validationId"]!.GetValue<Guid>());
            Assert.Equal(revision.Validation.RegulatoryEvidenceStatus,
                json["validation"]!["regulatoryEvidenceStatus"]!.GetValue<string>());
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_03_cross_owner_access_is_safe_not_found()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            await scenario.AppendAsync(1);
            var host = cleanup.Register("host", await scenario.CreateHostAsync(scenario.OutsiderId));

            using var response = await GetBoundedAsync(host.Client, scenario.HistoryRoute, "RH-03");
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            AssertNoProtectedPayload(body);
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_04_cross_plan_and_cross_project_revision_ids_are_not_retrievable()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            var primary = await scenario.AppendAsync(1);
            var foreignPlanRevision = await scenario.AppendAsync(1, scenario.ProjectId, scenario.OtherPlanId);
            var foreignProjectRevision = await scenario.AppendAsync(1, scenario.OtherProjectId, scenario.OtherProjectPlanId);
            var host = cleanup.Register("host", await scenario.CreateHostAsync());

            using var crossPlan = await GetBoundedAsync(
                host.Client, scenario.RevisionRoute(foreignPlanRevision.RevisionId), "RH-04-cross-plan");
            using var crossProject = await GetBoundedAsync(
                host.Client,
                scenario.RevisionRoute(primary.RevisionId, scenario.OtherProjectId, scenario.OtherProjectPlanId),
                "RH-04-cross-project-route");
            using var inverse = await GetBoundedAsync(
                host.Client, scenario.RevisionRoute(foreignProjectRevision.RevisionId), "RH-04-cross-project-revision");

            Assert.Equal(HttpStatusCode.NotFound, crossPlan.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, crossProject.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, inverse.StatusCode);
            AssertNoProtectedPayload(await crossPlan.Content.ReadAsStringAsync());
            AssertNoProtectedPayload(await crossProject.Content.ReadAsStringAsync());
            AssertNoProtectedPayload(await inverse.Content.ReadAsStringAsync());
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_05_authorization_version_advance_between_checks_rejects_stale_read()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            await scenario.AppendAsync(1);
            var host = cleanup.Register("host", await scenario.CreateHostAsync(afterRead: async () =>
            {
                await using var writer = scenario.CreateContext();
                await using var transaction = await writer.Database.BeginTransactionAsync();
                var store = new ProjectAuthorizationVersionStore(writer);
                Assert.Equal(2, await store.TryIncrementAsync(scenario.ProjectId, 1, default));
                await transaction.CommitAsync();
            }));

            using var response = await GetBoundedAsync(host.Client, scenario.HistoryRoute, "RH-05");
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            AssertNoProtectedPayload(body);
            Assert.Equal(2, await scenario.AuthorizationVersionAsync());
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_06_atomic_owner_revocation_and_version_advance_rejects_read()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            await scenario.AppendAsync(1);
            var host = cleanup.Register("host", await scenario.CreateHostAsync(afterRead: async () =>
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
            }));

            using var response = await GetBoundedAsync(host.Client, scenario.HistoryRoute, "RH-06");
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            AssertNoProtectedPayload(body);
            Assert.Equal((scenario.OutsiderId, 2L), await scenario.AuthorizationStateAsync());
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_07_cursor_remains_anchored_after_atomic_head_advance()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            await scenario.AppendAsync(1);
            var second = await scenario.AppendAsync(2);
            var third = await scenario.AppendAsync(3);
            var host = cleanup.Register("host", await scenario.CreateHostAsync());

            using var firstResponse = await GetBoundedAsync(
                host.Client, scenario.HistoryRoute + "?pageSize=1", "RH-07-first-page");
            var first = JsonNode.Parse(await firstResponse.Content.ReadAsStringAsync())!;
            var cursor = first["nextCursor"]!.GetValue<string>();
            var fourth = await scenario.AppendAsync(4);
            using var continuationResponse = await GetBoundedAsync(
                host.Client,
                scenario.HistoryRoute + "?pageSize=1&cursor=" + Uri.EscapeDataString(cursor),
                "RH-07-continuation");
            using var freshResponse = await GetBoundedAsync(
                host.Client, scenario.HistoryRoute + "?pageSize=1", "RH-07-fresh-page");
            var continuation = JsonNode.Parse(await continuationResponse.Content.ReadAsStringAsync())!;
            var fresh = JsonNode.Parse(await freshResponse.Content.ReadAsStringAsync())!;

            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
            Assert.Equal(HttpStatusCode.OK, continuationResponse.StatusCode);
            Assert.Equal(HttpStatusCode.OK, freshResponse.StatusCode);
            Assert.Equal(third.RevisionId, first["revisions"]![0]!["revisionId"]!.GetValue<Guid>());
            Assert.Equal(second.RevisionId, continuation["revisions"]![0]!["revisionId"]!.GetValue<Guid>());
            Assert.Equal(fourth.RevisionId, fresh["revisions"]![0]!["revisionId"]!.GetValue<Guid>());
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_08_authorization_reader_unavailable_maps_to_503()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            var unavailable = new MySqlConnectionStringBuilder(scenario.ConnectionString)
            {
                Port = 1,
                ConnectionTimeout = 1,
                Pooling = false,
            };
            var host = cleanup.Register(
                "host",
                await scenario.CreateHostAsync(connectionString: unavailable.ConnectionString));

            using var response = await GetBoundedAsync(host.Client, scenario.HistoryRoute, "RH-08");
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            AssertNoProtectedPayload(body);
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_09_bounded_EF_database_timeout_maps_to_504()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            var interceptor = new HistoryQueryTimeoutInterceptor();
            var host = cleanup.Register("host", await scenario.CreateHostAsync(interceptor: interceptor));

            var elapsed = Stopwatch.StartNew();
            using var response = await GetBoundedAsync(host.Client, scenario.HistoryRoute, "RH-09");
            elapsed.Stop();
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.Equal(1, interceptor.InjectionCount);
            Assert.True(elapsed.Elapsed < HttpCancellationLimit,
                $"RH-09 did not return before its {HttpCancellationLimit.TotalSeconds:F0}-second cancellation limit.");
            AssertNoProtectedPayload(body);
            // This remains deterministic EF interception-level coverage. It does not execute or investigate a
            // MySql.Data wire-level command timeout. Provider error 1205 remains unavailable/503, not timeout/504.
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_10_caller_cancellation_reaches_EF_history_command_interceptor()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            await scenario.AppendAsync(1);
            var interceptor = new EfCancellationProbeInterceptor();
            var host = cleanup.Register("host", await scenario.CreateHostAsync(interceptor: interceptor));
            using var cancellation = new CancellationTokenSource();

            WriteDiagnostic("RH-10", "HTTP_START", scenario.DiagnosticId);
            var request = host.Client.GetAsync(scenario.HistoryRoute, cancellation.Token);
            await interceptor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await request.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(1, interceptor.InterceptionCount);
            Assert.True(interceptor.CancellationObserved);
            WriteDiagnostic("RH-10", "CANCELLATION_OBSERVED", scenario.DiagnosticId);
            // The interceptor cancels before provider command execution. This proves HTTP/application/EF interception
            // propagation only; it is not wire-level MySql.Data cancellation evidence.
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_11_non_positive_authorization_version_fails_closed()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            await scenario.AppendAsync(1);
            await using (var writer = scenario.CreateContext())
            {
                await writer.Set<ProjectRecord>().Where(project => project.Id == scenario.ProjectId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(project => project.AuthorizationVersion, 0));
            }
            var host = cleanup.Register("host", await scenario.CreateHostAsync());

            using var response = await GetBoundedAsync(host.Client, scenario.HistoryRoute, "RH-11");
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            AssertNoProtectedPayload(body);
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_12_failure_problem_exposes_no_protected_revision_data()
    {
        await RunScenarioAsync(async (scenario, cleanup) =>
        {
            var revision = await scenario.AppendAsync(1);
            var host = cleanup.Register("host", await scenario.CreateHostAsync(scenario.OutsiderId));

            var route = scenario.RevisionRoute(revision.RevisionId);
            using var response = await GetBoundedAsync(host.Client, route, "RH-12");
            var body = await response.Content.ReadAsStringAsync();
            var problem = JsonNode.Parse(body)!.AsObject();

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            AssertNoProtectedPayload(body);
            Assert.Equal(6, problem.Count);
            Assert.Equal(ProblemDetailsDefaults.GetTypeForCode(SharedErrorCodes.NotFound),
                problem["type"]!.GetValue<string>());
            Assert.Equal("Not Found", problem["title"]!.GetValue<string>());
            Assert.Equal((int)HttpStatusCode.NotFound, problem["status"]!.GetValue<int>());
            Assert.Equal(route, problem["instance"]!.GetValue<string>());
            Assert.Equal(SharedErrorCodes.NotFound, problem["code"]!.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(problem["traceId"]!.GetValue<string>()));

            var allowedFields = new[] { "type", "title", "status", "instance", "code", "traceId" };
            Assert.All(problem, property => Assert.Contains(property.Key, allowedFields));
            foreach (var property in problem.Where(property => property.Key != "instance"))
            {
                var value = property.Value?.ToJsonString() ?? "null";
                Assert.DoesNotContain(scenario.OwnerId.ToString(), value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(revision.RevisionId.ToString(), value, StringComparison.OrdinalIgnoreCase);
            }
        });
    }

    [Fact]
    public async Task RH_MYSQL_HTTP_13_disposable_database_is_removed_by_failure_cleanup()
    {
        var database = await DisposableMySqlDatabase.CreateAsync();
        var diagnosticId = DatabaseDiagnosticId(database.Name);
        WriteDiagnostic("RH-13", "DATABASE_CREATED", diagnosticId);

        var originalFailure = new SyntheticTestFailureException();
        var observedFailure = await Assert.ThrowsAsync<SyntheticTestFailureException>(async () =>
        {
            try
            {
                await using var context = BuildMindMigrationTests.CreateContext(database.ConnectionString);
                await context.Database.MigrateAsync();
                throw originalFailure;
            }
            catch (Exception exception)
            {
                await ThrowAfterCleanupAsync(
                    exception,
                    () => DropAndVerifyDatabaseAsync(database, "RH-13", diagnosticId));
            }
        });

        Assert.Same(originalFailure, observedFailure);
    }

    [Fact]
    public async Task F04_successful_cleanup_rethrows_the_original_failure_instance()
    {
        var originalFailure = new SyntheticTestFailureException();

        var observedFailure = await Assert.ThrowsAsync<SyntheticTestFailureException>(() =>
            ThrowAfterCleanupAsync(originalFailure, () => Task.CompletedTask));

        Assert.Same(originalFailure, observedFailure);
    }

    [Fact]
    public async Task F04_cleanup_failure_keeps_the_original_failure_first()
    {
        var originalFailure = new SyntheticTestFailureException();
        var cleanupFailure = new CleanupTestFailureException();

        var observedFailure = await Assert.ThrowsAsync<AggregateException>(() =>
            ThrowAfterCleanupAsync(originalFailure, () => Task.FromException(cleanupFailure)));

        Assert.Collection(
            observedFailure.InnerExceptions,
            exception => Assert.Same(originalFailure, exception),
            exception => Assert.Same(cleanupFailure, exception));
    }

    [Fact]
    public async Task F04_HTTP_hard_limit_cancels_and_observes_the_request()
    {
        var handler = new CancellationProbeHandler();
        using var client = new HttpClient(handler);

        var observedFailure = await Assert.ThrowsAsync<TimeoutException>(() =>
            GetBoundedAsync(
                client,
                "https://buildmind.invalid/f04-timeout",
                "F04-hard-limit",
                TimeSpan.FromSeconds(5),
                TimeSpan.FromMilliseconds(50),
                TimeSpan.FromSeconds(1)));

        Assert.Contains("hard HTTP wait limit", observedFailure.Message, StringComparison.Ordinal);
        await handler.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task F04_ordinary_test_failure_remains_first_when_registered_cleanups_fail()
    {
        var originalFailure = new SyntheticTestFailureException();
        var hostCleanupFailure = new HostCleanupTestFailureException();
        var scenarioCleanupFailure = new CleanupTestFailureException();

        var observedFailure = await Assert.ThrowsAsync<AggregateException>(() =>
            ExecuteWithCleanupAsync(cleanup =>
            {
                cleanup.Register("scenario", new DelegateAsyncDisposable(() => throw scenarioCleanupFailure));
                cleanup.Register("host", new DelegateAsyncDisposable(() => throw hostCleanupFailure));
                throw originalFailure;
            }));

        Assert.Collection(
            observedFailure.InnerExceptions,
            exception => Assert.Same(originalFailure, exception),
            exception => Assert.Same(hostCleanupFailure, exception),
            exception => Assert.Same(scenarioCleanupFailure, exception));
    }

    [Fact]
    public async Task F04_client_disposal_failure_does_not_prevent_application_disposal()
    {
        var clientFailure = new ClientCleanupTestFailureException();
        var applicationFailure = new HostCleanupTestFailureException();
        var applicationDisposalAttempted = false;

        var observedFailure = await Assert.ThrowsAsync<AggregateException>(() =>
            DisposeHostResourcesAsync(
                () => throw clientFailure,
                () =>
                {
                    applicationDisposalAttempted = true;
                    return Task.FromException(applicationFailure);
                },
                "test",
                TimeSpan.FromSeconds(1)));

        Assert.True(applicationDisposalAttempted);
        Assert.Collection(
            observedFailure.InnerExceptions,
            exception => Assert.Same(clientFailure, exception),
            exception => Assert.Same(applicationFailure, exception));
    }

    [Fact]
    public async Task F04_application_disposal_timeout_is_bounded_and_late_failure_is_observed()
    {
        var applicationCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var observedFailure = await Assert.ThrowsAsync<TimeoutException>(() =>
            DisposeHostResourcesAsync(
                () => { },
                () => applicationCleanup.Task,
                "test",
                TimeSpan.FromMilliseconds(50)));

        Assert.Contains("observation limit", observedFailure.Message, StringComparison.Ordinal);
        applicationCleanup.SetException(new HostCleanupTestFailureException());
        await Task.Delay(50);
    }

    private static Task RunScenarioAsync(Func<Scenario, CleanupStack, Task> testBody) =>
        ExecuteWithCleanupAsync(async cleanup =>
        {
            var scenario = cleanup.Register("scenario", await Scenario.CreateAsync());
            await testBody(scenario, cleanup);
        });

    private static async Task ExecuteWithCleanupAsync(Func<CleanupStack, Task> operation)
    {
        var cleanup = new CleanupStack();
        Exception? originalFailure = null;
        try
        {
            await operation(cleanup).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            originalFailure = exception;
        }

        var cleanupFailures = await cleanup.DisposeAllAsync().ConfigureAwait(false);
        if (originalFailure is not null)
        {
            if (cleanupFailures.Count == 0)
                ExceptionDispatchInfo.Capture(originalFailure).Throw();

            throw new AggregateException(
                "The test operation failed and cleanup also failed; the original failure is first.",
                new[] { originalFailure }.Concat(cleanupFailures));
        }

        ThrowCleanupFailures(cleanupFailures);
    }

    private static void ThrowCleanupFailures(IReadOnlyList<Exception> cleanupFailures)
    {
        if (cleanupFailures.Count == 0)
            return;

        if (cleanupFailures.Count == 1)
            ExceptionDispatchInfo.Capture(cleanupFailures[0]).Throw();

        throw new AggregateException("Multiple cleanup operations failed.", cleanupFailures);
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

    private static async Task<HttpResponseMessage> GetBoundedAsync(
        HttpClient client,
        string route,
        string scenario,
        TimeSpan? cancellationLimit = null,
        TimeSpan? hardLimit = null,
        TimeSpan? cancellationObservationLimit = null)
    {
        var effectiveCancellationLimit = cancellationLimit ?? HttpCancellationLimit;
        var effectiveHardLimit = hardLimit ?? HttpHardLimit;
        var effectiveObservationLimit = cancellationObservationLimit ?? HttpCancellationObservationLimit;
        WriteDiagnostic(scenario, "HTTP_START");
        using var cancellation = new CancellationTokenSource(effectiveCancellationLimit);
        var request = client.GetAsync(route, cancellation.Token);
        try
        {
            var response = await request.WaitAsync(effectiveHardLimit).ConfigureAwait(false);
            WriteDiagnostic(scenario, $"HTTP_COMPLETE_{(int)response.StatusCode}");
            return response;
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            WriteDiagnostic(scenario, "HTTP_CANCELLATION_LIMIT");
            throw new TimeoutException(
                $"{scenario} exceeded its {effectiveCancellationLimit.TotalSeconds:F0}-second HTTP cancellation limit.",
                exception);
        }
        catch (TimeoutException exception)
        {
            WriteDiagnostic(scenario, "HTTP_HARD_LIMIT");
            await cancellation.CancelAsync();
            await ObserveRequestAfterCancellationAsync(request, scenario, effectiveObservationLimit);
            throw new TimeoutException(
                $"{scenario} exceeded its {effectiveHardLimit.TotalSeconds:F2}-second hard HTTP wait limit.",
                exception);
        }
    }

    private static async Task ObserveRequestAfterCancellationAsync(
        Task<HttpResponseMessage> request,
        string scenario,
        TimeSpan observationLimit)
    {
        try
        {
            using var response = await request.WaitAsync(observationLimit).ConfigureAwait(false);
            WriteDiagnostic(scenario, "HTTP_STOPPED_AFTER_CANCELLATION");
        }
        catch (OperationCanceledException)
        {
            WriteDiagnostic(scenario, "HTTP_CANCELLATION_OBSERVED");
        }
        catch (TimeoutException)
        {
            WriteDiagnostic(scenario, "HTTP_NOT_STOPPED_AFTER_CANCELLATION");
            _ = request.ContinueWith(
                static completedRequest =>
                {
                    if (completedRequest.Status == TaskStatus.RanToCompletion)
                        completedRequest.Result.Dispose();
                    else if (completedRequest.IsFaulted)
                        _ = completedRequest.Exception;
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception)
        {
            WriteDiagnostic(scenario, "HTTP_FAILED_AFTER_CANCELLATION");
        }
    }

    private static async Task ThrowAfterCleanupAsync(
        Exception originalFailure,
        Func<Task> cleanup)
    {
        Exception failureToThrow = originalFailure;
        try
        {
            await cleanup().ConfigureAwait(false);
        }
        catch (Exception cleanupFailure)
        {
            failureToThrow = new AggregateException(
                "The operation failed and its cleanup also failed; the original failure is first.",
                originalFailure,
                cleanupFailure);
        }

        ExceptionDispatchInfo.Capture(failureToThrow).Throw();
    }

    private static async Task DropAndVerifyDatabaseAsync(
        DisposableMySqlDatabase database,
        string scenario,
        string diagnosticId)
    {
        WriteDiagnostic(scenario, "CLEANUP_START", diagnosticId);
        var cleanup = DropAndVerifyDatabaseCoreAsync(database);
        try
        {
            await cleanup.WaitAsync(CleanupHardLimit).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            WriteDiagnostic(scenario, "CLEANUP_HARD_LIMIT", diagnosticId);
            ObserveLateCleanup(cleanup, scenario, diagnosticId, "CLEANUP");
            throw new TimeoutException(
                $"{scenario} cleanup exceeded its {CleanupHardLimit.TotalSeconds:F0}-second hard wait limit.",
                exception);
        }

        WriteDiagnostic(scenario, "CLEANUP_VERIFIED", diagnosticId);
    }

    private static async Task DropAndVerifyDatabaseCoreAsync(DisposableMySqlDatabase database)
    {
        await database.DisposeAsync();
        if (await DatabaseExistsAsync(database.Name).ConfigureAwait(false))
            throw new InvalidOperationException("Disposable test database cleanup could not be verified.");
    }

    private static void ObserveLateCleanup(
        Task cleanup,
        string scenario,
        string diagnosticId,
        string phase) =>
        _ = cleanup.ContinueWith(
            completedCleanup =>
            {
                if (completedCleanup.IsFaulted)
                {
                    _ = completedCleanup.Exception;
                    WriteDiagnostic(scenario, $"{phase}_LATE_FAILED_AFTER_TIMEOUT", diagnosticId);
                }
                else if (completedCleanup.IsCanceled)
                {
                    WriteDiagnostic(scenario, $"{phase}_LATE_CANCELED_AFTER_TIMEOUT", diagnosticId);
                }
                else
                {
                    WriteDiagnostic(scenario, $"{phase}_LATE_COMPLETED_AFTER_TIMEOUT", diagnosticId);
                }

                // This diagnostic is evidence only: late completion cannot retroactively alter a completed test result.
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static async Task DisposeHostResourcesAsync(
        Action disposeClient,
        Func<Task> disposeApplication,
        string diagnosticId,
        TimeSpan observationLimit)
    {
        var failures = new List<Exception>();
        try
        {
            disposeClient();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
            WriteDiagnostic("fixture", "HOST_CLIENT_DISPOSE_FAILED", diagnosticId);
        }

        Task? applicationCleanup = null;
        try
        {
            WriteDiagnostic("fixture", "HOST_CLEANUP_START", diagnosticId);
            applicationCleanup = disposeApplication();
            await applicationCleanup.WaitAsync(observationLimit).ConfigureAwait(false);
            WriteDiagnostic("fixture", "HOST_CLEANUP_COMPLETE", diagnosticId);
        }
        catch (TimeoutException exception) when (applicationCleanup is { IsCompleted: false })
        {
            failures.Add(new TimeoutException(
                $"Test host cleanup exceeded its {observationLimit.TotalSeconds:F0}-second observation limit.",
                exception));
            WriteDiagnostic("fixture", "HOST_CLEANUP_HARD_LIMIT", diagnosticId);
            ObserveLateCleanup(applicationCleanup, "fixture", diagnosticId, "HOST_CLEANUP");
        }
        catch (Exception exception)
        {
            failures.Add(exception);
            WriteDiagnostic("fixture", "HOST_CLEANUP_FAILED", diagnosticId);
        }

        ThrowCleanupFailures(failures);
    }

    private static void WriteDiagnostic(string scenario, string phase, string? databaseId = null) =>
        Console.WriteLine(
            databaseId is null
                ? $"RH_MYSQL_HTTP_DIAGNOSTIC scenario={scenario} phase={phase}"
                : $"RH_MYSQL_HTTP_DIAGNOSTIC scenario={scenario} phase={phase} database={databaseId}");

    private static string DatabaseDiagnosticId(string name) =>
        name.Length >= 8 ? name[^8..] : throw new InvalidOperationException("Disposable database name is invalid.");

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
        public string DiagnosticId => DatabaseDiagnosticId(database.Name);
        public string HistoryRoute => HistoryRouteFor(ProjectId, PlanId);

        public static async Task<Scenario> CreateAsync()
        {
            var database = await DisposableMySqlDatabase.CreateAsync();
            var scenario = new Scenario(database);
            WriteDiagnostic("fixture", "DATABASE_CREATED", scenario.DiagnosticId);
            try
            {
                WriteDiagnostic("fixture", "MIGRATION_START", scenario.DiagnosticId);
                await using var context = scenario.CreateContext();
                await context.Database.MigrateAsync();
                WriteDiagnostic("fixture", "MIGRATION_COMPLETE", scenario.DiagnosticId);
                await scenario.SeedAsync(context);
                WriteDiagnostic("fixture", "SEED_COMPLETE", scenario.DiagnosticId);
                return scenario;
            }
            catch (Exception originalFailure)
            {
                WriteDiagnostic("fixture", "CREATE_FAILED_CLEANUP_START", scenario.DiagnosticId);
                await ThrowAfterCleanupAsync(
                    originalFailure,
                    () => DropAndVerifyDatabaseAsync(database, "fixture-create-failure", scenario.DiagnosticId));
                throw new UnreachableException();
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
            return new TestHost(app, client, DiagnosticId);
        }

        public async ValueTask DisposeAsync()
        {
            await DropAndVerifyDatabaseAsync(database, "fixture", DiagnosticId);
        }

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

    private sealed class TestHost(WebApplication app, HttpClient client, string databaseId) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public ValueTask DisposeAsync() => new(DisposeHostResourcesAsync(
            Client.Dispose,
            () => app.DisposeAsync().AsTask(),
            databaseId,
            CleanupHardLimit));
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

    private sealed class HistoryQueryTimeoutInterceptor : DbCommandInterceptor
    {
        private int injected;

        public int InjectionCount => Volatile.Read(ref injected);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM `plans`", StringComparison.OrdinalIgnoreCase) &&
                Interlocked.CompareExchange(ref injected, 1, 0) == 0)
            {
                WriteDiagnostic("RH-09", "EF_DATABASE_TIMEOUT_INJECTED");
                // PlanHistoryDatabaseRead deliberately classifies only failures whose chain proves database origin.
                // A bare TimeoutException is not such proof. DbUpdateException is the EF database-failure envelope
                // already covered by the production classifier; the inner timeout selects CommandTimeout/504.
                throw new DbUpdateException(
                    "Synthetic EF database failure at the history-query boundary.",
                    new TimeoutException("Synthetic bounded database command timeout."));
            }

            return new(result);
        }
    }

    private sealed class EfCancellationProbeInterceptor : DbCommandInterceptor
    {
        private int interceptionCount;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int InterceptionCount => Volatile.Read(ref interceptionCount);
        public bool CancellationObserved { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("FROM `plans`", StringComparison.OrdinalIgnoreCase))
                return result;

            Interlocked.Increment(ref interceptionCount);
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

    private sealed class CancellationProbeHandler : HttpMessageHandler
    {
        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new UnreachableException();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved.TrySetResult();
                throw;
            }
        }
    }

    private sealed class CleanupStack
    {
        private readonly List<(string Kind, IAsyncDisposable Resource)> resources = [];

        public T Register<T>(string kind, T resource) where T : IAsyncDisposable
        {
            resources.Add((kind, resource));
            return resource;
        }

        public async Task<IReadOnlyList<Exception>> DisposeAllAsync()
        {
            var failures = new List<Exception>();
            for (var index = resources.Count - 1; index >= 0; index--)
            {
                var resource = resources[index];
                try
                {
                    await resource.Resource.DisposeAsync();
                }
                catch (AggregateException exception)
                {
                    failures.AddRange(exception.InnerExceptions);
                    WriteDiagnostic("fixture", CleanupFailurePhase(resource.Kind));
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                    WriteDiagnostic("fixture", CleanupFailurePhase(resource.Kind));
                }
            }

            return failures;
        }

        private static string CleanupFailurePhase(string kind) => kind switch
        {
            "host" => "HOST_REGISTERED_CLEANUP_FAILED",
            "scenario" => "SCENARIO_REGISTERED_CLEANUP_FAILED",
            _ => "REGISTERED_CLEANUP_FAILED",
        };
    }

    private sealed class DelegateAsyncDisposable(Func<ValueTask> dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => dispose();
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
    private sealed class CleanupTestFailureException : Exception;
    private sealed class HostCleanupTestFailureException : Exception;
    private sealed class ClientCleanupTestFailureException : Exception;
}
