using System.Text.Json;
using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Integration;

namespace BuildMind.Infrastructure.Tests.Integration;

/// <summary>
/// Isolated bridge tests with synthetic, non-authoritative fakes.
/// They do not certify M2 frame/edge correctness, M5 persistence, M7 evidence review,
/// M4 atomic transitions or real database wiring.
/// </summary>
public sealed class M6GenerationTrustedInputContextBridgeTests
{
    private static readonly Guid ProjectId = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid LandId = Guid.Parse("10000000-0000-4000-8000-000000000002");
    private static readonly Guid RequirementsId = Guid.Parse("10000000-0000-4000-8000-000000000003");
    private static readonly Guid ActorId = Guid.Parse("10000000-0000-4000-8000-000000000005");
    private static readonly Guid OtherId = Guid.Parse("20000000-0000-4000-8000-000000000001");
    private static readonly GenerationAuthorizationSnapshot Authority = new(ProjectId, ActorId, 7);

    private const string InputJson = """
    {
      "projectId":"10000000-0000-4000-8000-000000000001",
      "landRevisionId":"10000000-0000-4000-8000-000000000002",
      "requirementsRevisionId":"10000000-0000-4000-8000-000000000003",
      "schemaVersion":"m6-generation-input/0.1-draft",
      "land":{
        "schemaVersion":"metric-land/0.1-draft",
        "coordinateSystem":{
          "type":"localCartesian","unit":"m","origin":{"x":0,"y":0},
          "xDirection":"right","yDirection":"up"
        },
        "boundary":{
          "exterior":[{"x":0,"y":0},{"x":10,"y":0},{"x":10,"y":8},{"x":0,"y":8},{"x":0,"y":0}],
          "holes":[]
        }
      },
      "roomProgram":{
        "level":0,"catalogueVersion":"synthetic-fixture-v1",
        "rooms":[{"slotId":"10000000-0000-4000-8000-000000000004",
          "roomType":"bedroom","dimensions":{"minWidthM":2,"minDepthM":2,"maxWidthM":null,"maxDepthM":null}}]
      },
      "adjacencyPreferences":[],
      "regulatoryEvidence":{
        "status":"REVIEWED","ruleSetVersion":"synthetic-review-1",
        "constraints":[{
          "ruleId":"TEST_SETBACK","type":"setback",
          "source":{"sourceVersion":"test-1","sourceLocator":"test-policy","jurisdiction":"test-area"},
          "parcelEdgeIndex":0,"distanceM":0.25,
          "applicability":{"status":"APPLICABLE","basis":"test applicability"},
          "reviewedBy":"10000000-0000-4000-8000-000000000005",
          "reviewReference":"synthetic-review"
        }],
        "gaps":[]
      },
      "seed":42
    }
    """;

    private static GenerationInputDto Input(string? json = null) =>
        GenerationContractBoundary.Parse<GenerationInputDto>(json ?? InputJson);

    private static RequirementReadinessResult Ready(Guid projectId = default, Guid landId = default)
    {
        if (projectId == Guid.Empty) projectId = ProjectId;
        if (landId == Guid.Empty) landId = LandId;
        var requirements = new RequirementRevision(RequirementsId, projectId, 1, "test-schema", "test-catalogue",
            new RequirementContent(1, [new RoomCount("bedroom", 1)]), DateTimeOffset.UtcNow);
        return new(RequirementReadinessStatus.Ready,
            new RequirementReadinessSnapshot(projectId, landId, requirements, DateTimeOffset.UtcNow), []);
    }

    private static ConfirmedLandRevision Land(Guid projectId = default, Guid landId = default)
    {
        if (projectId == Guid.Empty) projectId = ProjectId;
        if (landId == Guid.Empty) landId = LandId;
        using var json = JsonDocument.Parse("{\"exterior\":[]}");
        return new(projectId, landId, "test-m2-land-v1", json.RootElement.Clone());
    }

    private sealed class ReadySource : IRequirementReadinessSource
    {
        public RequirementReadinessResult? Response { get; set; } = Ready();
        public int Calls { get; private set; }
        public Guid LastProject { get; private set; }
        public Guid LastActor { get; private set; }
        public Task<RequirementReadinessResult> GetAsync(Guid project, Guid actor, CancellationToken token)
        {
            Calls++;
            LastProject = project;
            LastActor = actor;
            return Task.FromResult(Response!);
        }
    }

    private sealed class LandSource : IConfirmedLandRevisionPort
    {
        public ConfirmedLandRevision? Response { get; set; } = Land();
        public int Calls { get; private set; }
        public Task<ConfirmedLandRevision?> GetAsync(Guid project, Guid revision, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(Response);
        }
    }

    private sealed class Materializer : IGenerationCanonicalInputMaterializer
    {
        public GenerationInputDto? Response { get; set; } = Input();
        public int Calls { get; private set; }
        public Task<GenerationInputDto?> MaterializeVerifiedAsync(
            GenerationAuthorizationSnapshot authority, RequirementReadinessSnapshot readiness,
            ConfirmedLandRevision land, int seed, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(Response);
        }
    }

    private sealed class RevisionVerifier : IGenerationCanonicalRevisionVerifier
    {
        public bool Current { get; set; } = true;
        public int Calls { get; private set; }
        public Task<bool> AreCurrentAsync(GenerationAuthorizationSnapshot authority, Guid land, Guid req, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(Current);
        }
    }

    private sealed class Scenario
    {
        public ReadySource Requirements { get; } = new();
        public LandSource Land { get; } = new();
        public Materializer Materializer { get; } = new();
        public RevisionVerifier Revisions { get; } = new();
        public M6GenerationTrustedInputContextBridge Bridge => new(Requirements, Land, Materializer, Revisions);
        public Task<GenerationInputResolution> Resolve(
            GenerationAuthorizationSnapshot? authority = null, Guid? land = null, Guid? req = null, int seed = 42) =>
            Bridge.ResolveAsync(authority ?? Authority, land ?? LandId, req ?? RequirementsId, seed, CancellationToken.None);
    }

    [Fact]
    public async Task Ready_requires_matching_M5_M2_canonical_snapshot_and_revision_guard()
    {
        var s = new Scenario();
        var outcome = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.Ready, outcome.Status);
        Assert.Same(s.Materializer.Response, outcome.Input);
        Assert.Equal(1, s.Requirements.Calls);
        Assert.Equal(ProjectId, s.Requirements.LastProject);
        Assert.Equal(ActorId, s.Requirements.LastActor);
        Assert.Equal(1, s.Land.Calls);
        Assert.Equal(1, s.Revisions.Calls);
        Assert.Equal(1, s.Materializer.Calls);
    }

    [Fact]
    public async Task Invalid_authority_fails_before_reading_any_project_data()
    {
        var s = new Scenario();
        var outcome = await s.Resolve(new GenerationAuthorizationSnapshot(Guid.Empty, ActorId, 7));
        Assert.Equal(GenerationInputResolutionStatus.Unauthorized, outcome.Status);
        Assert.Equal(0, s.Requirements.Calls);
        Assert.Equal(0, s.Land.Calls);
    }

    [Fact]
    public async Task M5_incomplete_blocks_land_materialization_and_job_input()
    {
        var s = new Scenario();
        s.Requirements.Response = new(RequirementReadinessStatus.Incomplete, null, ["TEST_MISSING_REQUIREMENTS"]);
        var outcome = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.Incomplete, outcome.Status);
        Assert.Null(outcome.Input);
        Assert.Equal(0, s.Land.Calls);
        Assert.Equal(0, s.Materializer.Calls);
    }

    [Fact]
    public async Task M5_unavailable_fails_closed_without_leaking_provider_codes()
    {
        var s = new Scenario();
        s.Requirements.Response = new(RequirementReadinessStatus.Unavailable, null, ["PRIVATE_BACKEND_MESSAGE"]);
        var outcome = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.Unavailable, outcome.Status);
        Assert.DoesNotContain("PRIVATE_BACKEND_MESSAGE", outcome.DiagnosticCodes ?? []);
        Assert.Equal(0, s.Land.Calls);
    }

    [Fact]
    public async Task Mismatched_expected_revision_is_stale_and_never_reaches_land_port()
    {
        var s = new Scenario();
        var outcome = await s.Resolve(land: OtherId);
        Assert.Equal(GenerationInputResolutionStatus.StaleRevision, outcome.Status);
        Assert.Equal(0, s.Land.Calls);
        Assert.Equal(0, s.Materializer.Calls);
    }

    [Fact]
    public async Task Mismatched_expected_requirements_are_stale()
    {
        var s = new Scenario();
        var outcome = await s.Resolve(req: OtherId);
        Assert.Equal(GenerationInputResolutionStatus.StaleRevision, outcome.Status);
        Assert.Equal(0, s.Land.Calls);
    }

    [Fact]
    public async Task Cross_project_M5_readiness_snapshot_is_not_accepted()
    {
        var s = new Scenario();
        s.Requirements.Response = Ready(projectId: OtherId);
        var outcome = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.Unavailable, outcome.Status);
        Assert.Equal(0, s.Land.Calls);
    }

    [Fact]
    public async Task Missing_or_mismatched_M2_land_fails_closed()
    {
        var s = new Scenario();
        s.Land.Response = Land(projectId: OtherId);
        var mismatch = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.Unavailable, mismatch.Status);
        Assert.Equal(0, s.Materializer.Calls);

        s.Land.Response = null;
        var missing = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.Unavailable, missing.Status);
    }

    [Fact]
    public async Task M4_revision_guard_rejects_stale_head_before_materialization()
    {
        var s = new Scenario();
        s.Revisions.Current = false;
        var outcome = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.StaleRevision, outcome.Status);
        Assert.Equal(0, s.Materializer.Calls);
    }

    [Fact]
    public async Task Canonical_materializer_missing_or_foreign_payload_fails_closed()
    {
        var s = new Scenario();
        s.Materializer.Response = null;
        Assert.Equal(GenerationInputResolutionStatus.Unavailable, (await s.Resolve()).Status);
        s.Materializer.Response = Input(InputJson.Replace(
            "\"projectId\":\"10000000-0000-4000-8000-000000000001\"",
            "\"projectId\":\"20000000-0000-4000-8000-000000000001\"", StringComparison.Ordinal));
        Assert.Equal(GenerationInputResolutionStatus.Unavailable, (await s.Resolve()).Status);
    }

    [Fact]
    public async Task Unreviewed_regulatory_evidence_does_not_create_ready_generation_input()
    {
        var s = new Scenario();
        var unreviewed = InputJson.Replace("\"status\":\"REVIEWED\"", "\"status\":\"UNVERIFIED\"", StringComparison.Ordinal)
            .Replace("\"gaps\":[]", "\"gaps\":[{\"code\":\"EVIDENCE_NOT_REVIEWED\"}]", StringComparison.Ordinal);
        s.Materializer.Response = Input(unreviewed);
        var outcome = await s.Resolve();
        Assert.Equal(GenerationInputResolutionStatus.Incomplete, outcome.Status);
        Assert.Null(outcome.Input);
    }

    [Fact]
    public async Task Invalid_authority_during_revision_recheck_fails_closed_without_source_call()
    {
        var s = new Scenario();
        Assert.False(await s.Bridge.AreRevisionsCurrentAsync(
            new GenerationAuthorizationSnapshot(ProjectId, Guid.Empty, 7), LandId, RequirementsId, CancellationToken.None));
        Assert.Equal(0, s.Revisions.Calls);
    }

    [Fact]
    public async Task Revision_recheck_propagates_authoritative_stale_result()
    {
        var s = new Scenario();
        Assert.True(await s.Bridge.AreRevisionsCurrentAsync(Authority, LandId, RequirementsId, CancellationToken.None));
        s.Revisions.Current = false;
        Assert.False(await s.Bridge.AreRevisionsCurrentAsync(Authority, LandId, RequirementsId, CancellationToken.None));
        Assert.Equal(2, s.Revisions.Calls);
    }

    [Fact]
    public async Task Cancellation_stops_before_accessing_any_dependency()
    {
        var s = new Scenario();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            s.Bridge.ResolveAsync(Authority, LandId, RequirementsId, 42, cts.Token));
        Assert.Equal(0, s.Requirements.Calls);
    }
}
