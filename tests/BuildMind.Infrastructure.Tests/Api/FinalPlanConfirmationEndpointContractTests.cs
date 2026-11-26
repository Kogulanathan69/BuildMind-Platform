using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Errors;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Diagnostics;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class FinalPlanConfirmationEndpointContractTests
{
    private static readonly Guid ProjectId = Guid.Parse("77000000-0000-4000-8000-000000000001");
    private static readonly Guid PlanId = Guid.Parse("77000000-0000-4000-8000-000000000002");
    private static readonly Guid RevisionId = Guid.Parse("77000000-0000-4000-8000-000000000003");
    private static readonly Guid ConfirmationId = Guid.Parse("77000000-0000-4000-8000-000000000004");
    private static readonly Guid ValidationId = Guid.Parse("77000000-0000-4000-8000-000000000005");
    private static readonly Guid ActorId = Guid.Parse("77000000-0000-4000-8000-000000000006");
    private const string GeometryHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ProtectedMarker = "protected-final-confirmation-value";

    [Fact]
    public void Existing_development_registration_does_not_activate_final_confirmation()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development",
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PlanEditorFeatureRegistration.RevisionHistoryEnabledKey] = "true",
            ["Database:Enabled"] = "true",
        });

        Assert.True(builder.AddM3RevisionHistoryApi(m1AuthenticationEnabled: true));

        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ImplementationType == typeof(FinalPlanConfirmationEndpointModule));
        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IFinalPlanConfirmationApplicationFacade));
    }

    [Fact]
    public async Task Authenticated_valid_request_returns_only_minimal_confirmed_snapshot()
    {
        var facade = new StubFacade(Confirmed(ConfirmationPublicationStatus.Acknowledged));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!.AsObject();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(4, json.Count);
        Assert.Equal(ConfirmationId, json["confirmationId"]!.GetValue<Guid>());
        Assert.Equal(RevisionId, json["revisionId"]!.GetValue<Guid>());
        Assert.Equal("Acknowledged", json["publicationStatus"]!.GetValue<string>());
        Assert.NotNull(json["confirmedAtUtc"]);
        Assert.DoesNotContain("confirmedBy", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("validationId", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("geometryHash", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, facade.Calls);
        Assert.Equal(
            new ConfirmPlanCommand(ProjectId, PlanId, RevisionId, GeometryHash, true),
            facade.LastCommand);
    }

    [Fact]
    public async Task Explicit_false_warning_acknowledgement_is_valid_and_preserved()
    {
        var confirmation = Snapshot() with { WarningAcknowledgement = false };
        var facade = new StubFacade(new ConfirmationResult(ConfirmationStatus.Confirmed, confirmation)
        {
            PublicationStatus = ConfirmationPublicationStatus.Acknowledged,
        });
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody(acknowledgedWarnings: false));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(false, facade.LastCommand?.AcknowledgedWarnings);
    }

    [Fact]
    public async Task Anonymous_request_is_rejected_before_the_facade()
    {
        var facade = new StubFacade(Confirmed(ConfirmationPublicationStatus.Acknowledged));
        await using var app = await Host(facade);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, Route, ValidBody());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, facade.Calls);
    }

    [Fact]
    public async Task Malformed_authenticated_actor_is_rejected_before_the_facade()
    {
        var facade = new StubFacade(Confirmed(ConfirmationPublicationStatus.Acknowledged));
        await using var app = await Host(facade);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-M3-Test-Auth", "invalid");

        using var response = await PostAsync(client, Route, ValidBody());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, facade.Calls);
    }

    public static TheoryData<string, string> InvalidRequests => new()
    {
        { Route, "{}" },
        { Route, $$"""{"revisionId":"{{RevisionId}}","expectedGeometryHash":"{{GeometryHash}}"}""" },
        { Route, $$"""{"revisionId":"{{RevisionId}}","expectedGeometryHash":"{{GeometryHash}}","acknowledgedWarnings":null}""" },
        { Route, $$"""{"revisionId":"{{RevisionId}}","expectedGeometryHash":"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","acknowledgedWarnings":true}""" },
        { Route, $$"""{"revisionId":"{{RevisionId}}","revisionId":"{{RevisionId}}","expectedGeometryHash":"{{GeometryHash}}","acknowledgedWarnings":true}""" },
        { Route, $$"""{"revisionId":"{{RevisionId}}","expectedGeometryHash":"{{GeometryHash}}","acknowledgedWarnings":true,"ownerId":"{{ActorId}}"}""" },
        { Route, $$"""{"revisionId":"not-a-guid","expectedGeometryHash":"{{GeometryHash}}","acknowledgedWarnings":true}""" },
        { $"/api/v1/projects/not-a-guid/plans/{PlanId}/confirm", ValidBody() },
        { $"/api/v1/projects/{ProjectId}/plans/{Guid.Empty}/confirm", ValidBody() },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Invalid_or_noncanonical_requests_are_400_without_reaching_protected_work(
        string route,
        string body)
    {
        var facade = new StubFacade(Confirmed(ConfirmationPublicationStatus.Acknowledged));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, route, body);
        var responseBody = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SharedErrorCodes.ValidationFailed, ProblemCode(responseBody));
        AssertRestrictedProblem(responseBody, allowGenericDetail: false);
        AssertNoProtectedResponse(responseBody);
        Assert.Equal(0, facade.Calls);
    }

    [Fact]
    public async Task Non_json_request_is_415_without_reaching_the_facade()
    {
        var facade = new StubFacade(Confirmed(ConfirmationPublicationStatus.Acknowledged));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);
        using var content = new StringContent(ValidBody(), Encoding.UTF8, "text/plain");

        using var response = await client.PostAsync(Route, content);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(SharedErrorCodes.UnsupportedMediaType, ProblemCode(body));
        AssertRestrictedProblem(body, allowGenericDetail: false);
        Assert.Equal(0, facade.Calls);
    }

    public static TheoryData<ConfirmationStatus, HttpStatusCode, string> SettledFailures => new()
    {
        { ConfirmationStatus.Unauthorized, HttpStatusCode.NotFound, SharedErrorCodes.NotFound },
        { ConfirmationStatus.RevisionNotFound, HttpStatusCode.NotFound, SharedErrorCodes.NotFound },
        { ConfirmationStatus.GeometryHashMismatch, HttpStatusCode.Conflict, PlanEditorErrorCodes.GeometryHashMismatch },
        { ConfirmationStatus.StaleInputs, HttpStatusCode.Conflict, PlanEditorErrorCodes.CandidateBindingMismatch },
        { ConfirmationStatus.NotCurrentRevision, HttpStatusCode.Conflict, PlanEditorErrorCodes.RevisionConflict },
        { ConfirmationStatus.ValidationStale, HttpStatusCode.UnprocessableEntity, PlanEditorErrorCodes.ValidationEvidenceExpired },
        { ConfirmationStatus.BlockingIssues, HttpStatusCode.UnprocessableEntity, PlanEditorErrorCodes.ConfirmationBlocked },
        { ConfirmationStatus.WarningAcknowledgementRequired, HttpStatusCode.UnprocessableEntity, PlanEditorErrorCodes.WarningAcknowledgementRequired },
        { ConfirmationStatus.DependencyUnavailable, HttpStatusCode.ServiceUnavailable, PlanEditorErrorCodes.DependencyUnavailable },
        { ConfirmationStatus.DependencyTimeout, HttpStatusCode.GatewayTimeout, PlanEditorErrorCodes.DependencyTimeout },
        { ConfirmationStatus.InvalidDependencyResponse, HttpStatusCode.InternalServerError, PlanEditorErrorCodes.InvalidDependencyResponse },
        { ConfirmationStatus.UnexpectedInternalFailure, HttpStatusCode.InternalServerError, PlanEditorErrorCodes.UnexpectedInternalFailure },
    };

    [Theory]
    [MemberData(nameof(SettledFailures))]
    public async Task Settled_failures_map_to_restricted_problems_without_protected_payload(
        ConfirmationStatus status,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        var facade = new StubFacade(new ConfirmationResult(status));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(expectedCode, ProblemCode(body));
        AssertRestrictedProblem(body, expectedStatus == HttpStatusCode.InternalServerError);
        AssertNoProtectedResponse(body);
        Assert.Equal(1, facade.Calls);
    }

    [Fact]
    public async Task Transaction_uncertainty_exposes_no_reconciliation_identifiers()
    {
        var result = new ConfirmationResult(ConfirmationStatus.TransactionOutcomeUnknown)
        {
            ExpectedConfirmationId = ConfirmationId,
            ExpectedRevisionId = RevisionId,
        };
        var facade = new StubFacade(result);
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(PlanEditorErrorCodes.TransactionOutcomeUnknown, ProblemCode(body));
        AssertRestrictedProblem(body, allowGenericDetail: true);
        AssertNoProtectedResponse(body);
    }

    [Fact]
    public async Task Malformed_transaction_uncertainty_is_an_invalid_dependency_response()
    {
        var facade = new StubFacade(new ConfirmationResult(ConfirmationStatus.TransactionOutcomeUnknown));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(PlanEditorErrorCodes.InvalidDependencyResponse, ProblemCode(body));
        AssertRestrictedProblem(body, allowGenericDetail: true);
        AssertNoProtectedResponse(body);
    }

    [Fact]
    public async Task Unsettled_duplicate_and_publication_outcomes_fail_closed_without_selecting_a_contract()
    {
        var results = new[]
        {
            new ConfirmationResult(ConfirmationStatus.AlreadyConfirmed),
            Confirmed(ConfirmationPublicationStatus.OutcomeUnknown),
        };

        foreach (var result in results)
        {
            var facade = new StubFacade(result);
            await using var app = await Host(facade);
            using var client = AuthenticatedClient(app);

            using var response = await PostAsync(client, Route, ValidBody());
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal(SharedErrorCodes.InternalError, ProblemCode(body));
            AssertRestrictedProblem(body, allowGenericDetail: true);
            AssertNoProtectedResponse(body);
        }
    }

    [Fact]
    public async Task Malformed_success_shape_is_rejected_without_disclosure()
    {
        var malformed = Confirmed(ConfirmationPublicationStatus.Acknowledged) with
        {
            Confirmation = Snapshot() with { ConfirmedRevisionId = Guid.NewGuid() },
        };
        var facade = new StubFacade(malformed);
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(PlanEditorErrorCodes.InvalidDependencyResponse, ProblemCode(body));
        AssertNoProtectedResponse(body);
    }

    [Fact]
    public async Task Foreign_confirmed_actor_success_is_rejected_without_disclosure()
    {
        var malformed = Confirmed(ConfirmationPublicationStatus.Acknowledged) with
        {
            Confirmation = Snapshot() with { ConfirmedBy = Guid.NewGuid() },
        };
        var facade = new StubFacade(malformed);
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(PlanEditorErrorCodes.InvalidDependencyResponse, ProblemCode(body));
        AssertNoProtectedResponse(body);
        Assert.Equal(1, facade.Calls);
    }

    [Fact]
    public async Task Caller_cancellation_reaches_the_facade_once()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var facade = new StubFacade(new ConfirmationResult(ConfirmationStatus.UnexpectedInternalFailure))
        {
            Handler = async (_, cancellationToken) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new ConfirmationResult(ConfirmationStatus.UnexpectedInternalFailure);
            },
        };
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);
        using var cancellation = new CancellationTokenSource();

        var request = PostAsync(client, Route, ValidBody(), cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, facade.Calls);
    }

    private static string Route => $"/api/v1/projects/{ProjectId}/plans/{PlanId}/confirm";

    private static string ValidBody(bool acknowledgedWarnings = true) =>
        $$"""{"revisionId":"{{RevisionId}}","expectedGeometryHash":"{{GeometryHash}}","acknowledgedWarnings":{{acknowledgedWarnings.ToString().ToLowerInvariant()}}}""";

    private static ConfirmationResult Confirmed(ConfirmationPublicationStatus publicationStatus) =>
        new(ConfirmationStatus.Confirmed, Snapshot())
        {
            PublicationStatus = publicationStatus,
        };

    private static PlanConfirmationSnapshot Snapshot() => new(
        ConfirmationId,
        ProjectId,
        PlanId,
        RevisionId,
        GeometryHash,
        ValidationId,
        ActorId,
        DateTimeOffset.Parse("2026-11-24T20:00:00Z"),
        WarningAcknowledgement: true);

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string route,
        string body,
        CancellationToken cancellationToken = default)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.PostAsync(route, content, cancellationToken);
    }

    private static HttpClient AuthenticatedClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-M3-Test-Auth", "yes");
        return client;
    }

    private static async Task<WebApplication> Host(IFinalPlanConfirmationApplicationFacade facade)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing",
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication("M3FinalConfirmationTest")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("M3FinalConfirmationTest", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = ProblemDetailsDefaults.Apply);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
        builder.Services.AddSingleton(facade);

        var app = builder.Build();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        new FinalPlanConfirmationEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));
        await app.StartAsync();
        return app;
    }

    private static string ProblemCode(string body) =>
        JsonNode.Parse(body)!["code"]!.GetValue<string>();

    private static void AssertRestrictedProblem(string body, bool allowGenericDetail)
    {
        var problem = JsonNode.Parse(body)!.AsObject();
        var allowed = allowGenericDetail
            ? new[] { "type", "title", "status", "detail", "instance", "code", "traceId" }
            : new[] { "type", "title", "status", "instance", "code", "traceId" };
        Assert.All(problem, property => Assert.Contains(property.Key, allowed));
        Assert.All(allowed, property => Assert.True(problem.ContainsKey(property)));
        if (allowGenericDetail)
            Assert.Equal(ProblemDetailsDefaults.InternalErrorDetail, problem["detail"]!.GetValue<string>());
    }

    private static void AssertNoProtectedResponse(string body)
    {
        foreach (var value in new[]
                 {
                     RevisionId.ToString(),
                     ConfirmationId.ToString(),
                     ValidationId.ToString(),
                     ActorId.ToString(),
                     GeometryHash,
                     ProtectedMarker,
                     "confirmedBy",
                     "geometryHash",
                     "validationId",
                 })
        {
            Assert.DoesNotContain(value, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class StubFacade(ConfirmationResult result) : IFinalPlanConfirmationApplicationFacade
    {
        public int Calls { get; private set; }
        public ConfirmPlanCommand? LastCommand { get; private set; }
        public Func<ConfirmPlanCommand, CancellationToken, Task<ConfirmationResult>>? Handler { get; init; }

        public Task<ConfirmationResult> ConfirmAsync(
            ConfirmPlanCommand command,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            LastCommand = command;
            return Handler is null
                ? Task.FromResult(result)
                : Handler(command, cancellationToken);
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
            if (!Request.Headers.TryGetValue("X-M3-Test-Auth", out var auth))
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [new Claim(
                    ClaimTypes.NameIdentifier,
                    auth == "invalid" ? "not-a-guid" : ActorId.ToString())],
                Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
