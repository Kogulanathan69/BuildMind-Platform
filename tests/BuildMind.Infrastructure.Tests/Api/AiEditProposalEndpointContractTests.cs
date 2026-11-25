using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Diagnostics;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Tests.Support;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class AiEditProposalEndpointContractTests
{
    private static readonly Guid ProjectId = Guid.Parse("78000000-0000-4000-8000-000000000001");
    private static readonly Guid PlanId = Guid.Parse("78000000-0000-4000-8000-000000000002");
    private static readonly Guid BaseRevisionId = Guid.Parse("78000000-0000-4000-8000-000000000003");
    private static readonly Guid CandidateId = Guid.Parse("78000000-0000-4000-8000-000000000004");
    private static readonly Guid ActorId = Guid.Parse("78000000-0000-4000-8000-000000000005");
    private static readonly Guid LandRevisionId = Guid.Parse("78000000-0000-4000-8000-000000000006");
    private static readonly Guid RequirementsRevisionId = Guid.Parse("78000000-0000-4000-8000-000000000007");
    private static readonly Guid CommandId = Guid.Parse("78000000-0000-4000-8000-000000000008");
    private static readonly Guid FloorId = Guid.Parse("78000000-0000-4000-8000-000000000009");
    private static readonly Guid ValidationId = Guid.Parse("78000000-0000-4000-8000-000000000010");
    private const string Instruction = "Move the kitchen one metre east.";
    private const string ProtectedMarker = "private-ai-provider-owner-secret";

    [Fact]
    public async Task Valid_authenticated_request_returns_only_validated_candidate_fields()
    {
        var facade = new StubFacade(Success());
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!.AsObject();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(9, json.Count);
        Assert.Equal(CandidateId, json["candidateId"]!.GetValue<Guid>());
        Assert.Equal(ProjectId, json["projectId"]!.GetValue<Guid>());
        Assert.Equal(PlanId, json["planId"]!.GetValue<Guid>());
        Assert.Equal(BaseRevisionId, json["baseRevisionId"]!.GetValue<Guid>());
        Assert.NotNull(json["candidateGeometry"]);
        Assert.NotNull(json["validation"]);
        Assert.Null(json["ownerId"]);
        Assert.Null(json["commandId"]);
        Assert.Null(json["correlationId"]);
        Assert.Equal(1, facade.Calls);
        Assert.Equal(ProjectId, facade.LastCommand?.ProjectId);
        Assert.Equal(PlanId, facade.LastCommand?.PlanId);
        Assert.Equal(BaseRevisionId, facade.LastCommand?.ExpectedBaseRevisionId);
        Assert.Equal(Instruction, facade.LastCommand?.CustomerInstruction);
        Assert.False(string.IsNullOrWhiteSpace(facade.LastCommand?.CorrelationId));
        Assert.DoesNotContain(ProtectedMarker, facade.LastCommand!.CorrelationId, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anonymous_request_is_rejected_before_the_facade()
    {
        var facade = new StubFacade(Success());
        await using var app = await Host(facade);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, Route, ValidBody());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, facade.Calls);
    }

    public static TheoryData<string, string> InvalidRequests => new()
    {
        { $"/api/v1/projects/not-a-guid/plans/{PlanId}/ai-edit/proposals", ValidBody() },
        { $"/api/v1/projects/{Guid.Empty}/plans/{PlanId}/ai-edit/proposals", ValidBody() },
        { $"/api/v1/projects/{ProjectId}/plans/not-a-guid/ai-edit/proposals", ValidBody() },
        { $"/api/v1/projects/{ProjectId}/plans/{Guid.Empty}/ai-edit/proposals", ValidBody() },
        { Route, "{}" },
        { Route, $$"""{"expectedBaseRevisionId":"{{Guid.Empty}}","customerInstruction":"{{Instruction}}"}""" },
        { Route, "{\"expectedBaseRevisionId\":\"not-a-guid\",\"customerInstruction\":\"move room\"}" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}"}""" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}","customerInstruction":null}""" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}","customerInstruction":""}""" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}","customerInstruction":"   "}""" },
        { Route, JsonSerializer.Serialize(new { expectedBaseRevisionId = BaseRevisionId, customerInstruction = new string('x', AiEditProposalHttpRequestValidator.MaximumInstructionLength + 1) }) },
        { Route, "{" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}","expectedBaseRevisionId":"{{BaseRevisionId}}","customerInstruction":"{{Instruction}}"}""" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}","customerInstruction":"{{Instruction}}","unexpected":true}""" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}","customerInstruction":"{{Instruction}}","actorId":"{{ActorId}}"}""" },
        { Route, $$"""{"expectedBaseRevisionId":"{{BaseRevisionId}}","customerInstruction":"{{Instruction}}","ownerId":"{{ActorId}}"}""" },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Invalid_requests_are_400_without_invoking_the_facade(string route, string body)
    {
        var facade = new StubFacade(Success());
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, route, body);
        var responseBody = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SharedErrorCodes.ValidationFailed, ProblemCode(responseBody));
        AssertNoProtectedFailurePayload(responseBody);
        Assert.Equal(0, facade.Calls);
    }

    [Fact]
    public async Task Non_json_request_is_415_without_invoking_the_facade()
    {
        var facade = new StubFacade(Success());
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);
        using var content = new StringContent(ValidBody(), Encoding.UTF8, "text/plain");

        using var response = await client.PostAsync(Route, content);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(0, facade.Calls);
    }

    public static TheoryData<AiEditOrchestrationStatus, HttpStatusCode, string> FailureStatuses => new()
    {
        { AiEditOrchestrationStatus.InvalidRequest, HttpStatusCode.BadRequest, PlanEditorErrorCodes.InvalidEditCommand },
        { AiEditOrchestrationStatus.Unauthorized, HttpStatusCode.NotFound, SharedErrorCodes.NotFound },
        { AiEditOrchestrationStatus.RevisionNotFound, HttpStatusCode.NotFound, SharedErrorCodes.NotFound },
        { AiEditOrchestrationStatus.StaleBaseRevision, HttpStatusCode.Conflict, PlanEditorErrorCodes.RevisionConflict },
        { AiEditOrchestrationStatus.StaleInputs, HttpStatusCode.Conflict, PlanEditorErrorCodes.CandidateBindingMismatch },
        { AiEditOrchestrationStatus.InvalidDependencyResponse, HttpStatusCode.InternalServerError, PlanEditorErrorCodes.InvalidDependencyResponse },
        { AiEditOrchestrationStatus.ProposalUnavailable, HttpStatusCode.ServiceUnavailable, PlanEditorErrorCodes.DependencyUnavailable },
        { AiEditOrchestrationStatus.ProposalRejected, HttpStatusCode.UnprocessableEntity, PlanEditorErrorCodes.AiProposalInvalid },
        { AiEditOrchestrationStatus.ProposalInvalid, HttpStatusCode.UnprocessableEntity, PlanEditorErrorCodes.AiProposalInvalid },
        { AiEditOrchestrationStatus.DependencyUnavailable, HttpStatusCode.ServiceUnavailable, PlanEditorErrorCodes.DependencyUnavailable },
        { AiEditOrchestrationStatus.DependencyTimeout, HttpStatusCode.GatewayTimeout, PlanEditorErrorCodes.DependencyTimeout },
        { AiEditOrchestrationStatus.CandidateRejected, HttpStatusCode.UnprocessableEntity, PlanEditorErrorCodes.InvalidDependencyResponse },
        { AiEditOrchestrationStatus.CandidatePersistenceOutcomeUnknown, HttpStatusCode.InternalServerError, PlanEditorErrorCodes.PersistenceOutcomeUnknown },
        { AiEditOrchestrationStatus.ValidationUnavailable, HttpStatusCode.ServiceUnavailable, PlanEditorErrorCodes.ValidationUnavailable },
        { AiEditOrchestrationStatus.ValidationRejected, HttpStatusCode.UnprocessableEntity, PlanEditorErrorCodes.ValidationEvidenceInvalid },
        { AiEditOrchestrationStatus.UnexpectedInternalFailure, HttpStatusCode.InternalServerError, PlanEditorErrorCodes.UnexpectedInternalFailure },
    };

    [Theory]
    [MemberData(nameof(FailureStatuses))]
    public async Task Every_failure_status_maps_to_a_safe_problem(
        AiEditOrchestrationStatus status,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        var diagnostic = new PlanEditorDiagnostic(
            expectedCode,
            ProtectedMarker,
            PlanEditorDiagnosticSeverity.Critical,
            true,
            ProtectedMarker,
            ActorId,
            PlanEditorRetrySafety.Never);
        var facade = new StubFacade(new AiEditOrchestrationResult(status, Diagnostic: diagnostic));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(expectedCode, ProblemCode(body));
        AssertNoProtectedFailurePayload(body);
        Assert.Equal(1, facade.Calls);
    }

    [Fact]
    public async Task Unknown_null_and_incomplete_success_results_fail_closed()
    {
        var results = new AiEditOrchestrationResult?[]
        {
            null,
            new((AiEditOrchestrationStatus)999),
            new(AiEditOrchestrationStatus.CandidateCreated),
            new(AiEditOrchestrationStatus.CandidateCreated, Candidate(), ProtectedDiagnostic()),
        };

        foreach (var result in results)
        {
            var facade = new StubFacade(result);
            await using var app = await Host(facade);
            using var client = AuthenticatedClient(app);

            using var response = await PostAsync(client, Route, ValidBody());
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal(PlanEditorErrorCodes.InvalidDependencyResponse, ProblemCode(body));
            AssertNoProtectedFailurePayload(body);
            Assert.Equal(1, facade.Calls);
        }
    }

    [Theory]
    [InlineData("project")]
    [InlineData("plan")]
    [InlineData("owner")]
    public async Task Foreign_scope_candidate_success_is_rejected_without_disclosure(string field)
    {
        var candidate = field switch
        {
            "project" => Candidate() with { ProjectId = Guid.NewGuid() },
            "plan" => Candidate() with { PlanId = Guid.NewGuid() },
            _ => Candidate() with { OwnerId = Guid.NewGuid() },
        };
        var facade = new StubFacade(new AiEditOrchestrationResult(
            AiEditOrchestrationStatus.CandidateCreated,
            candidate));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(PlanEditorErrorCodes.InvalidDependencyResponse, ProblemCode(body));
        AssertNoProtectedFailurePayload(body);
    }

    [Fact]
    public async Task Contradictory_failure_candidate_is_rejected()
    {
        var facade = new StubFacade(new AiEditOrchestrationResult(
            AiEditOrchestrationStatus.DependencyUnavailable,
            Candidate(),
            ProtectedDiagnostic()));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(
            PlanEditorErrorCodes.InvalidDependencyResponse,
            ProblemCode(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Valid_reconciliation_candidate_is_not_exposed_on_unknown_persistence_outcome()
    {
        var facade = new StubFacade(new AiEditOrchestrationResult(
            AiEditOrchestrationStatus.CandidatePersistenceOutcomeUnknown,
            Candidate(),
            ProtectedDiagnostic()));
        await using var app = await Host(facade);
        using var client = AuthenticatedClient(app);

        using var response = await PostAsync(client, Route, ValidBody());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(PlanEditorErrorCodes.PersistenceOutcomeUnknown, ProblemCode(body));
        Assert.DoesNotContain(CandidateId.ToString(), body, StringComparison.OrdinalIgnoreCase);
        AssertNoProtectedFailurePayload(body);
    }

    [Fact]
    public async Task Caller_cancellation_reaches_the_facade_once()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var facade = new StubFacade(null)
        {
            Handler = async (_, cancellationToken) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new AiEditOrchestrationResult(AiEditOrchestrationStatus.UnexpectedInternalFailure);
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

    [Fact]
    public async Task Production_composition_and_development_registration_keep_ai_edit_disabled()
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
            descriptor.ImplementationType == typeof(AiEditProposalEndpointModule));
        Assert.DoesNotContain(builder.Services, descriptor =>
            descriptor.ServiceType == typeof(IAiEditApplicationFacade));

        await using var factory = new BuildMindApiFactory("Development");
        Assert.DoesNotContain(
            factory.Services.GetServices<IApiEndpointModule>(),
            module => module is AiEditProposalEndpointModule);
        Assert.Null(factory.Services.GetService<IAiEditApplicationFacade>());

        using var response = await factory.CreateClient().PostAsync(Route, Json(ValidBody()));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static string Route =>
        $"/api/v1/projects/{ProjectId}/plans/{PlanId}/ai-edit/proposals";

    private static string ValidBody() =>
        JsonSerializer.Serialize(new
        {
            expectedBaseRevisionId = BaseRevisionId,
            customerInstruction = Instruction,
        });

    private static AiEditOrchestrationResult Success() =>
        new(AiEditOrchestrationStatus.CandidateCreated, Candidate());

    private static CandidatePreviewSnapshot Candidate()
    {
        var geometryJson = JsonSerializer.Serialize(Geometry(), PlanEditorJson.StrictOptions);
        var geometryHash = PlanRevisionService.ComputeGeometryHash(geometryJson);
        return new CandidatePreviewSnapshot(
            CandidateId,
            ProjectId,
            PlanId,
            ActorId,
            BaseRevisionId,
            LandRevisionId,
            RequirementsRevisionId,
            CommandId,
            geometryJson,
            geometryHash,
            GeometrySchemaInfo.DraftVersion,
            Validation(geometryHash),
            DateTimeOffset.Parse("2026-11-25T00:00:00Z"),
            DateTimeOffset.Parse("2026-11-25T00:15:00Z"),
            CandidatePreviewStatus.Pending);
    }

    private static PlanGeometryDto Geometry() => new()
    {
        SchemaVersion = GeometrySchemaInfo.DraftVersion,
        ProjectId = ProjectId,
        PlanId = PlanId,
        LandRevisionId = LandRevisionId,
        RequirementsRevisionId = RequirementsRevisionId,
        CoordinateSystem = new CoordinateSystemDto
        {
            Type = "localCartesian",
            Unit = "m",
            Origin = new CoordinatePointDto { X = 0, Y = 0 },
            XDirection = "right",
            YDirection = "up",
        },
        Floors =
        [
            new FloorDto
            {
                Id = FloorId,
                Level = 0,
                Rooms = [],
                Walls = [],
                Openings = [],
            },
        ],
    };

    private static PlanValidationReferenceDto Validation(string geometryHash) => new()
    {
        ValidationId = ValidationId,
        ValidatorVersion = "synthetic-http-contract",
        GeometryHash = geometryHash,
        GeometryValid = true,
        RequirementsMatch = true,
        RegulatoryEvidenceStatus = "VERIFIED",
        HasBlockingIssues = false,
        ValidatedAtUtc = DateTimeOffset.Parse("2026-11-25T00:00:00Z"),
    };

    private static PlanEditorDiagnostic ProtectedDiagnostic() => new(
        PlanEditorErrorCodes.DependencyUnavailable,
        ProtectedMarker,
        PlanEditorDiagnosticSeverity.Critical,
        true,
        ProtectedMarker,
        ActorId,
        PlanEditorRetrySafety.Never);

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, "application/json");

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string route,
        string body,
        CancellationToken cancellationToken = default) =>
        client.PostAsync(route, Json(body), cancellationToken);

    private static HttpClient AuthenticatedClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-M3-AI-Test-Auth", "yes");
        return client;
    }

    private static async Task<WebApplication> Host(IAiEditApplicationFacade facade)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing",
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication("M3AiEditTest")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("M3AiEditTest", _ => { });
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
        new AiEditProposalEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));
        await app.StartAsync();
        return app;
    }

    private static string ProblemCode(string body) =>
        JsonNode.Parse(body)!["code"]!.GetValue<string>();

    private static void AssertNoProtectedFailurePayload(string body)
    {
        foreach (var value in new[]
                 {
                     ProtectedMarker,
                     ActorId.ToString(),
                     CandidateId.ToString(),
                     "ownerId",
                     "commandId",
                     "candidateGeometry",
                     "\"validation\":",
                 })
        {
            Assert.DoesNotContain(value, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class StubFacade(AiEditOrchestrationResult? result) : IAiEditApplicationFacade
    {
        public int Calls { get; private set; }
        public AiEditPreviewCommand? LastCommand { get; private set; }
        public Func<AiEditPreviewCommand, CancellationToken, Task<AiEditOrchestrationResult>>? Handler { get; init; }

        public Task<AiEditOrchestrationResult> PreviewAsync(
            AiEditPreviewCommand command,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            LastCommand = command;
            return Handler is null
                ? Task.FromResult(result!)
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
            if (Request.Headers["X-M3-AI-Test-Auth"] != "yes")
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, ActorId.ToString())],
                Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
