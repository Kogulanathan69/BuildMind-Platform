using System.Net;
using System.Text.Json.Nodes;
using BuildMind.API;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Infrastructure.Configuration;
using BuildMind.Infrastructure.Integration;
using BuildMind.Infrastructure.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Integration;

/// <summary>
/// D05 private generation transport contract tests. No database, outbound sockets or
/// authoritative regulatory evidence is involved in these synthetic test cases.
/// </summary>
public sealed class M6GenerationEngineClientTests
{
    private const string Token = "m6-d05-synthetic-test-token-0123456789abcdef";
    private const string Project = "10000000-0000-4000-8000-000000000001";
    private const string LandRevision = "10000000-0000-4000-8000-000000000002";
    private const string RequirementsRevision = "10000000-0000-4000-8000-000000000003";

    private static readonly string InputJson = """
    {
      "projectId":"10000000-0000-4000-8000-000000000001",
      "landRevisionId":"10000000-0000-4000-8000-000000000002",
      "requirementsRevisionId":"10000000-0000-4000-8000-000000000003",
      "schemaVersion":"m6-generation-input/0.1-draft",
      "land":{
        "schemaVersion":"metric-land/0.1-draft",
        "coordinateSystem":{
          "type":"localCartesian", "unit":"m", "origin":{"x":0,"y":0},
          "xDirection":"right", "yDirection":"up"
        },
        "boundary":{
          "exterior":[{"x":0,"y":0},{"x":10,"y":0},{"x":10,"y":8},{"x":0,"y":8},{"x":0,"y":0}],
          "holes":[]
        }
      },
      "roomProgram":{
        "level":0, "catalogueVersion":"synthetic-fixture-v1",
        "rooms":[{"slotId":"10000000-0000-4000-8000-000000000004",
          "roomType":"bedroom", "dimensions":{"minWidthM":2,"minDepthM":2,"maxWidthM":null,"maxDepthM":null}}]
      },
      "adjacencyPreferences":[],
      "regulatoryEvidence":{
        "status":"MISSING", "ruleSetVersion":null, "constraints":[],
        "gaps":[{"code":"SETBACK_EVIDENCE_MISSING"}]
      },
      "seed":42
    }
    """;

    // 200 is a successful typed transport response; the domain-level result remains
    // NEEDS_REVIEW because the synthetic input has no reviewed regulatory evidence.
    private static readonly string ResultJson = """
    {
      "projectId":"10000000-0000-4000-8000-000000000001",
      "landRevisionId":"10000000-0000-4000-8000-000000000002",
      "requirementsRevisionId":"10000000-0000-4000-8000-000000000003",
      "schemaVersion":"m6-generation-result/0.1-draft",
      "outcome":"NEEDS_REVIEW",
      "reasonCode":"SETBACK_EVIDENCE_MISSING",
      "algorithmVersion":null,
      "seed":42,
      "alternatives":[],
      "diagnostics":[{
        "code":"SETBACK_EVIDENCE_MISSING", "severity":"CRITICAL",
        "message":"Setback evidence is missing.", "path":null,
        "relatedEntityIds":[], "sourceReferenceIds":[]
      }]
    }
    """;

    private static GenerationInputDto Input() => GenerationContractBoundary.Parse<GenerationInputDto>(InputJson);

    private static PythonGenerationEngineClient Client(
        StubHttpHandler handler,
        string? token = Token,
        string? baseUrl = "http://127.0.0.1:8000/",
        bool enabled = true,
        int timeoutSeconds = 5) =>
        new(new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
            Options.Create(new ServicesOptions
            {
                Python = new InternalServiceOptions
                {
                    Enabled = enabled,
                    BaseUrl = baseUrl,
                    AuthToken = token,
                    TimeoutSeconds = timeoutSeconds,
                },
            }),
            new InternalServiceBulkhead());

    [Fact]
    public async Task Valid_typed_response_uses_private_token_and_exact_request_fields()
    {
        var handler = StubHttpHandler.Json(ResultJson);
        var result = await Client(handler).GenerateAsync(Input(), CancellationToken.None);

        Assert.Equal(GenerationOutcomes.NeedsReview, result.Outcome);
        Assert.Equal(Guid.Parse(Project), result.ProjectId);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("http://127.0.0.1:8000/plans/generate"), request.RequestUri);
        Assert.Equal(Token, Assert.Single(request.Headers.GetValues(InternalServiceOptions.AuthHeaderName)));
        Assert.False(request.Headers.Contains("Authorization"));
        Assert.False(request.Headers.Contains("Cookie"));
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        var body = JsonNode.Parse(Assert.Single(handler.RequestBodies)!)!.AsObject();
        Assert.Equal(Project, body["projectId"]!.GetValue<string>());
        Assert.Equal(42, body["seed"]!.GetValue<int>());
        Assert.Equal("m6-generation-input/0.1-draft", body["schemaVersion"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "http://127.0.0.1:8000/", true)]
    [InlineData("short", "http://127.0.0.1:8000/", true)]
    [InlineData(Token, "http://python.internal:8000/", true)]
    [InlineData(Token, "http://127.0.0.1:8000/", false)]
    [InlineData(Token, null, true)]
    public async Task Missing_or_unsafe_configuration_fails_closed_before_network(
        string? token, string? baseUrl, bool enabled)
    {
        var handler = StubHttpHandler.Json(ResultJson);
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler, token, baseUrl, enabled).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.Disabled, error.Kind);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, DependencyFailureKind.UnexpectedResponse)]
    [InlineData(HttpStatusCode.Forbidden, DependencyFailureKind.UnexpectedResponse)]
    [InlineData(HttpStatusCode.ServiceUnavailable, DependencyFailureKind.Unavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout, DependencyFailureKind.Timeout)]
    [InlineData(HttpStatusCode.TemporaryRedirect, DependencyFailureKind.UnexpectedResponse)]
    public async Task Downstream_http_failures_are_typed_and_not_retried(
        HttpStatusCode status, DependencyFailureKind expectedKind)
    {
        var handler = StubHttpHandler.Status(status);
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(expectedKind, error.Kind);
        Assert.Equal((int)status, error.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Network_failure_is_unavailable_and_does_not_expose_host()
    {
        var handler = StubHttpHandler.Throws(new HttpRequestException("private-internal-host"));
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.Unavailable, error.Kind);
        Assert.DoesNotContain("private-internal-host", error.Message);
    }

    [Fact]
    public async Task Timeout_is_bounded_and_mapped_to_dependency_timeout()
    {
        var handler = StubHttpHandler.Hangs();
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler, timeoutSeconds: 1).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.Timeout, error.Kind);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Caller_cancellation_propagates_without_turning_into_timeout()
    {
        var handler = StubHttpHandler.Hangs();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Client(handler).GenerateAsync(Input(), cancellation.Token));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"code\":\"UNAUTHENTICATED\"}")]
    public async Task Invalid_or_wrong_response_contract_is_rejected(string body)
    {
        var handler = StubHttpHandler.Json(body);
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.MalformedResponse, error.Kind);
    }

    [Fact]
    public async Task Unknown_json_member_is_rejected()
    {
        var node = JsonNode.Parse(ResultJson)!.AsObject();
        node["trustedApproval"] = true;
        var handler = StubHttpHandler.Json(node.ToJsonString());
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.MalformedResponse, error.Kind);
    }

    [Fact]
    public async Task Duplicate_json_member_is_rejected()
    {
        var duplicate = ResultJson.Replace("\"seed\":42", "\"seed\":42,\"seed\":42", StringComparison.Ordinal);
        var handler = StubHttpHandler.Json(duplicate);
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.MalformedResponse, error.Kind);
    }

    [Fact]
    public async Task Mismatched_revision_or_seed_is_rejected()
    {
        var node = JsonNode.Parse(ResultJson)!.AsObject();
        node["landRevisionId"] = "10000000-0000-4000-8000-000000000099";
        var handler = StubHttpHandler.Json(node.ToJsonString());
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.MalformedResponse, error.Kind);
    }

    [Fact]
    public async Task Non_json_content_type_is_rejected()
    {
        var handler = StubHttpHandler.Json(ResultJson, mediaType: "text/plain");
        var error = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(handler).GenerateAsync(Input(), CancellationToken.None));
        Assert.Equal(DependencyFailureKind.MalformedResponse, error.Kind);
    }

    [Fact]
    public void Api_di_registers_engine_port_without_registering_orchestrator()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new TestEnvironment("Testing"));
        services.AddBuildMindApiInfrastructure(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PythonGenerationEngineClient>(provider.GetRequiredService<IGenerationEngineClient>());
        Assert.Null(provider.GetService<BuildMind.Application.Features.Generation.Services.IGenerationJobOrchestrator>());
    }

    // Full API registration expects a hosting environment. Supply a synthetic,
    // isolated test environment rather than weakening the production validators.
    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "BuildMind.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
