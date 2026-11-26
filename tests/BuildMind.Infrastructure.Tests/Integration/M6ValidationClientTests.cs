using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Infrastructure.Configuration;
using BuildMind.Infrastructure.Integration;
using BuildMind.Infrastructure.Tests.Support;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Tests.Integration;

public sealed class M6ValidationClientTests
{
    private static readonly Guid Project = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Plan = Guid.Parse("10000000-0000-4000-8000-000000000002");
    private static readonly Guid Candidate = Guid.Parse("10000000-0000-4000-8000-000000000003");
    private static readonly Guid Land = Guid.Parse("10000000-0000-4000-8000-000000000004");
    private static readonly Guid Requirements = Guid.Parse("10000000-0000-4000-8000-000000000005");
    private static readonly Guid Validation = Guid.Parse("10000000-0000-4000-8000-000000000006");
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string LandHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Frame = "synthetic-frame-v1";
    private const string Token = "synthetic-internal-token-0123456789abcdef";

    private static PythonServiceClient Client(StubHttpHandler handler) => new(
        new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
        Options.Create(new ServicesOptions
        {
            Python = new InternalServiceOptions
            {
                Enabled = true,
                BaseUrl = "http://python.internal:8000/",
                TimeoutSeconds = 5,
                AuthToken = Token,
            }
        }),
        new InternalServiceBulkhead());

    private static string Response(Action<JsonObject>? change = null)
    {
        var response = new JsonObject
        {
            ["projectId"] = Project,
            ["planId"] = Plan,
            ["candidateId"] = Candidate,
            ["landRevisionId"] = Land,
            ["requirementsRevisionId"] = Requirements,
            ["validationId"] = Validation,
            ["coordinateFrameId"] = Frame,
            ["confirmedLandGeometryHash"] = LandHash,
            ["geometryHash"] = Hash,
            ["geometryValid"] = true,
            ["requirementsMatch"] = true,
            ["regulatoryEvidenceStatus"] = "REVIEWED",
            ["hasBlockingIssues"] = false,
            ["validatorVersion"] = "m6-plan-geometry/1",
            ["ruleSetVersion"] = "synthetic-rules-v1",
            ["validatedAtUtc"] = "2026-11-26T03:00:00.123456Z",
            ["diagnostics"] = new JsonArray(),
            ["validationIssueCodes"] = new JsonArray(),
            ["provenance"] = "SERVER_RESOLVED_EXACT_UTF8_GEOMETRY",
            ["freshnessPolicyVersion"] = null,
            ["freshUntilUtc"] = null,
        };
        change?.Invoke(response);
        return response.ToJsonString();
    }

    [Fact]
    public async Task Exact_bound_evidence_is_accepted_and_auth_is_private()
    {
        var handler = StubHttpHandler.Json(Response());

        var result = await Client(handler).ValidatePlanAsync(
            Project, Plan, Candidate, Hash, Land, Requirements, Frame, LandHash, CancellationToken.None);

        Assert.Equal(Validation, result.ValidationId);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri("http://python.internal:8000/plans/validate"), request.RequestUri);
        Assert.Equal(Token, Assert.Single(request.Headers.GetValues(InternalServiceOptions.AuthHeaderName)));
        Assert.False(request.Headers.Contains("Authorization"));
        var requestBody = Assert.Single(handler.RequestBodies);
        Assert.NotNull(requestBody);
        var body = JsonNode.Parse(requestBody)!.AsObject();
        Assert.Equal(4, body.Count);
        Assert.Equal(Project, body["projectId"]!.GetValue<Guid>());
        Assert.Equal(Hash, body["geometryHash"]!.GetValue<string>());
        Assert.DoesNotContain("geometryJson", body.Select(item => item.Key));
    }

    [Theory]
    [InlineData("projectId")]
    [InlineData("planId")]
    [InlineData("candidateId")]
    [InlineData("landRevisionId")]
    [InlineData("requirementsRevisionId")]
    [InlineData("validationId")]
    [InlineData("coordinateFrameId")]
    [InlineData("confirmedLandGeometryHash")]
    [InlineData("geometryHash")]
    [InlineData("validatorVersion")]
    [InlineData("provenance")]
    public async Task Altered_identity_or_provenance_is_rejected(string field)
    {
        var json = Response(response => response[field] = field switch
        {
            "geometryHash" => "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            "validatorVersion" => "unsupported",
            "provenance" => "CLIENT_SUPPLIED",
            "validationId" => Guid.Empty,
            "coordinateFrameId" => "other-frame",
            "confirmedLandGeometryHash" => "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
            _ => Guid.NewGuid(),
        });

        var failure = await Assert.ThrowsAsync<DependencyFailureException>(() => Client(StubHttpHandler.Json(json))
            .ValidatePlanAsync(Project, Plan, Candidate, Hash, Land, Requirements, Frame, LandHash, CancellationToken.None));

        Assert.Equal(DependencyFailureKind.MalformedResponse, failure.Kind);
    }

    [Fact]
    public async Task Diagnostic_codes_and_blocking_state_must_match()
    {
        var json = Response(response =>
        {
            response["hasBlockingIssues"] = true;
            response["diagnostics"] = new JsonArray(new JsonObject
            {
                ["code"] = "ROOM_INTERIORS_OVERLAP",
                ["severity"] = "CRITICAL",
                ["message"] = "Room interiors overlap.",
                ["path"] = null,
                ["relatedEntityIds"] = new JsonArray(),
                ["sourceReferenceIds"] = new JsonArray(),
            });
            response["validationIssueCodes"] = new JsonArray("DIFFERENT_CODE");
        });

        var failure = await Assert.ThrowsAsync<DependencyFailureException>(() => Client(StubHttpHandler.Json(json))
            .ValidatePlanAsync(Project, Plan, Candidate, Hash, Land, Requirements, Frame, LandHash, CancellationToken.None));

        Assert.Equal(DependencyFailureKind.MalformedResponse, failure.Kind);
    }

    [Fact]
    public async Task Dependency_status_is_not_reinterpreted_as_evidence()
    {
        var failure = await Assert.ThrowsAsync<DependencyFailureException>(() =>
            Client(StubHttpHandler.Status(HttpStatusCode.ServiceUnavailable)).ValidatePlanAsync(
                Project, Plan, Candidate, Hash, Land, Requirements, Frame, LandHash, CancellationToken.None));

        Assert.Equal(DependencyFailureKind.Unavailable, failure.Kind);
    }

    [Fact]
    public async Task Invalid_input_fails_before_network_io()
    {
        var handler = StubHttpHandler.Json(Response());
        await Assert.ThrowsAsync<ArgumentException>(() => Client(handler).ValidatePlanAsync(
            Project, Plan, Candidate, "not-a-hash", Land, Requirements, Frame, LandHash, CancellationToken.None));
        Assert.Equal(0, handler.Calls);
    }
}
