using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Errors;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Mutations;
using BuildMind.Application.Features.PlanEditor.Versioning;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class CandidateRejectEndpointContractTests
{
    private static readonly Guid Project = Guid.Parse("20000000-0000-4000-8000-000000000001");
    private static readonly Guid Plan = Guid.Parse("20000000-0000-4000-8000-000000000002");
    private static readonly Guid Candidate = Guid.Parse("20000000-0000-4000-8000-000000000003");
    private static readonly Guid Actor = Guid.Parse("20000000-0000-4000-8000-000000000004");
    private static readonly Guid Validation = Guid.Parse("20000000-0000-4000-8000-000000000005");
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Theory]
    [InlineData(AtomicMutationStatus.Succeeded)]
    [InlineData(AtomicMutationStatus.MatchingDuplicate)]
    public async Task Success_and_replay_preserve_frontend_response_contract(
        AtomicMutationStatus status)
    {
        var service = new StubService(Response(status));
        await using var host = await Host(service);
        using var response = await Post(host.Client, authenticated: true);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Candidate, json["candidateId"]!.GetValue<Guid>());
        Assert.Equal(Project, json["projectId"]!.GetValue<Guid>());
        Assert.Equal(Plan, json["planId"]!.GetValue<Guid>());
        Assert.Equal("Rejected", json["status"]!.GetValue<string>());
        Assert.Null(json["revision"]);
        Assert.Equal((Project, Plan, Candidate), service.LastScope!.Value);
    }

    [Fact]
    public async Task Authentication_is_required_before_service_dispatch()
    {
        var service = new StubService(Response(AtomicMutationStatus.Succeeded));
        await using var host = await Host(service);

        using var response = await Post(host.Client, authenticated: false);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(service.LastScope);
    }

    [Theory]
    [InlineData(AtomicMutationStatus.AuthorizationDenied, HttpStatusCode.NotFound, "NOT_FOUND")]
    [InlineData(AtomicMutationStatus.AuthorizationVersionMismatch, HttpStatusCode.Conflict, "REVISION_CONFLICT")]
    [InlineData(AtomicMutationStatus.CandidateStateConflict, HttpStatusCode.Conflict, "CANDIDATE_BINDING_MISMATCH")]
    [InlineData(AtomicMutationStatus.FingerprintConflict, HttpStatusCode.Conflict, "DUPLICATE_COMMAND")]
    [InlineData(AtomicMutationStatus.DependencyUnavailable, HttpStatusCode.ServiceUnavailable, "DEPENDENCY_UNAVAILABLE")]
    [InlineData(AtomicMutationStatus.TransactionOutcomeUnknown, HttpStatusCode.InternalServerError, "TRANSACTION_OUTCOME_UNKNOWN")]
    public async Task Failures_are_safely_classified(
        AtomicMutationStatus status,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        var service = new StubService(Response(status));
        await using var host = await Host(service);

        using var response = await Post(host.Client, authenticated: true);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(expectedCode, json["code"]!.GetValue<string>());
        Assert.DoesNotContain(Hash, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_route_identity_is_rejected_before_service_dispatch()
    {
        var service = new StubService(Response(AtomicMutationStatus.Succeeded));
        await using var host = await Host(service);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/projects/not-a-guid/plans/{Plan}/candidates/{Candidate}/reject");
        request.Headers.Add("X-M3-Reject-Test", "yes");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(service.LastScope);
    }

    private static CandidateStateMutationResponse Response(AtomicMutationStatus status)
    {
        var request = Request();
        if (status is AtomicMutationStatus.Succeeded or AtomicMutationStatus.MatchingDuplicate)
        {
            var evidence = new AtomicMutationEvidence(
                Candidate, Plan, request.CurrentAuthorization, request.Mutation);
            var result = new AtomicMutationResult(status, evidence);
            var payload = AtomicCandidatePayload.Create(
                Candidate, Project, Plan, CandidatePreviewStatus.Rejected, Hash, Validation);
            return status == AtomicMutationStatus.Succeeded
                ? CandidateStateMutationResponse.Succeeded(request, result, payload)
                : CandidateStateMutationResponse.MatchingDuplicate(request, result, payload);
        }

        if (status == AtomicMutationStatus.TransactionOutcomeUnknown)
        {
            return CandidateStateMutationResponse.OutcomeUnknown(
                request,
                new AtomicMutationResult(
                    status,
                    reconciliation: new ReconciliationReference(
                        Plan, request.CurrentAuthorization, request.Mutation)));
        }

        return CandidateStateMutationResponse.Failed(new AtomicMutationResult(status));
    }

    private static CandidateRejectMutationRequest Request()
    {
        var version = new AuthorizationVersion(1);
        var scope = AtomicMutationScope.Create(
            Project, Plan, Candidate,
            ProvisionalMutationOperation.CandidateReject, Actor, version);
        var fingerprint = MutationFingerprintProfileV1.Compute(
            new CandidateRejectFingerprintInput(
                new MutationFingerprintScope(Project, Plan, Candidate, Actor, version),
                Candidate));
        return CandidateRejectMutationRequest.Create(
            scope,
            new AuthorizationBinding(Project, Actor, version),
            new MutationIdentity(
                Candidate,
                ProvisionalMutationOperation.CandidateReject,
                MutationFingerprintProfileV1.ProfileNumber,
                fingerprint),
            Candidate);
    }

    private static async Task<TestHost> Host(StubService service)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = ProblemDetailsDefaults.Apply);
        builder.Services.AddAuthentication("RejectTest")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("RejectTest", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
        builder.Services.AddSingleton<IAtomicCandidateRejectService>(service);
        builder.Services.AddSingleton<IPlanRevisionHistoryService, StubRevisionHistoryService>();
        var app = builder.Build();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        new CandidateRejectEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));
        await app.StartAsync();
        return new TestHost(
            app,
            new HttpClient { BaseAddress = new Uri(app.Urls.Single()) });
    }

    private static async Task<HttpResponseMessage> Post(HttpClient client, bool authenticated)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/projects/{Project}/plans/{Plan}/candidates/{Candidate}/reject");
        if (authenticated)
            request.Headers.Add("X-M3-Reject-Test", "yes");
        return await client.SendAsync(request);
    }

    private sealed class StubService(CandidateStateMutationResponse response)
        : IAtomicCandidateRejectService
    {
        public (Guid Project, Guid Plan, Guid Candidate)? LastScope { get; private set; }

        public Task<CandidateStateMutationResponse> RejectAsync(
            Guid projectId,
            Guid planId,
            Guid candidateId,
            CancellationToken cancellationToken)
        {
            LastScope = (projectId, planId, candidateId);
            return Task.FromResult(response);
        }
    }

    private sealed class StubRevisionHistoryService : IPlanRevisionHistoryService
    {
        public Task<PlanRevisionHistoryPageResult> ListAsync(
            PlanRevisionHistoryQuery query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(PlanRevisionHistoryPageResult.Failure(
                PlanRevisionHistoryStatus.DeniedOrNotFound));

        public Task<PlanRevisionHistoryLookupResult> GetAsync(
            Guid projectId,
            Guid planId,
            Guid revisionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(PlanRevisionHistoryLookupResult.Failure(
                PlanRevisionHistoryStatus.DeniedOrNotFound));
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

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey("X-M3-Reject-Test"))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity(
                [new Claim("sub", Actor.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
