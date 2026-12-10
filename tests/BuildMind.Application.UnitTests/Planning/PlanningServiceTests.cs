using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Planning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Survey.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using LandRevision = BuildMind.Application.Features.Planning.LandRevision;

namespace BuildMind.Application.UnitTests.Planning;

public sealed class PlanningServiceTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();

    [Fact]
    public void Room_program_is_deterministic_and_uses_policy_dimensions()
    {
        var requirement = Requirement(("bedroom", 2), ("kitchen", 1));
        var (first, _) = GenerationService.BuildRoomProgram(requirement, Policy());
        var (second, _) = GenerationService.BuildRoomProgram(requirement, Policy());
        Assert.Equal(first!.Rooms.Select(r => r.SlotId), second!.Rooms.Select(r => r.SlotId));
        Assert.Equal(3, first.Rooms.Count);
        Assert.Equal(3.0, first.Rooms.First(r => r.RoomType == "bedroom").Dimensions.MinWidthM);
        Assert.Equal(GenerationSchemas.RoomCatalogue, first.CatalogueVersion);
    }

    [Theory]
    [InlineData("other-catalogue", 1, "bedroom", "CATALOGUE_UNSUPPORTED")]
    [InlineData("synthetic-fixture-v1", 2, "bedroom", "FLOOR_SCOPE_UNSUPPORTED")]
    [InlineData("synthetic-fixture-v1", 1, "garage", "ROOM_TYPE_UNSUPPORTED")]
    public void Unsupported_requirements_never_produce_a_program(string catalogue, int floors, string type, string code)
    {
        var requirement = new RequirementRevision(Guid.NewGuid(), Project, 1, "requirements/1", catalogue,
            new RequirementContent(floors, [new RoomCount(type, 1)]), DateTimeOffset.UtcNow);
        var (program, actual) = GenerationService.BuildRoomProgram(requirement, Policy());
        Assert.Null(program);
        Assert.Equal(code, actual);
    }

    [Fact]
    public void Adjacency_uses_first_slots_and_deduplicates_pairs()
    {
        var requirement = new RequirementRevision(Guid.NewGuid(), Project, 1, "requirements/1", "synthetic-fixture-v1",
            new RequirementContent(1, [new RoomCount("bedroom", 2), new RoomCount("kitchen", 1)], [],
                [new RoomRelationshipPreference("kitchen", "bedroom", "adjacent"), new RoomRelationshipPreference("bedroom", "kitchen", "separated"),
                 new RoomRelationshipPreference("bedroom", "bedroom", "adjacent")]), DateTimeOffset.UtcNow);
        var (program, _) = GenerationService.BuildRoomProgram(requirement, Policy());
        var adjacency = GenerationService.BuildAdjacency(requirement, program!);
        Assert.Single(adjacency);
        Assert.Equal("adjacent", adjacency[0].Relationship);
    }

    [Fact]
    public void Synthetic_evidence_is_labelled_and_covers_every_edge()
    {
        var evidence = GenerationService.SyntheticEvidence(Land(), Policy());
        Assert.Equal(RegulatoryEvidenceStatuses.Reviewed, evidence.Status);
        Assert.Equal(4, evidence.Constraints.Count);
        Assert.All(evidence.Constraints, c =>
        {
            Assert.Contains("Synthetic", c.Source.Jurisdiction, StringComparison.Ordinal);
            Assert.Equal("synthetic-fixture-not-reviewed", c.ReviewReference);
        });
    }

    [Fact]
    public async Task Evidence_mode_none_yields_missing_evidence_never_values()
    {
        var provider = new PolicyRegulatoryEvidenceProvider();
        var policy = Policy() with { EvidenceMode = PlanningSchemas.EvidenceModeNone };
        var evidence = (await provider.GetAsync(Project, Land(), Guid.NewGuid(), policy, default)).Evidence;
        Assert.Equal(RegulatoryEvidenceStatuses.Missing, evidence.Status);
        Assert.Empty(evidence.Constraints);
        Assert.Equal(PlanningSchemas.EvidenceModeNone, provider.Mode(policy));
    }

    [Fact]
    public async Task Successful_generation_persists_three_candidates_and_replays_idempotently()
    {
        var harness = new Harness();
        var command = harness.Command("key-success-1");
        var first = await harness.Service.StartAsync(Project, command, default);
        Assert.Equal(PlanningStatus.Success, first.Status);
        Assert.Equal(3, first.Value!.Candidates.Count);
        Assert.Equal(GenerationJobStatus.Succeeded, first.Value.Job.Status);
        Assert.All(first.Value.Candidates, c => Assert.StartsWith("sha256:", c.GeometryHash, StringComparison.Ordinal));

        var replay = await harness.Service.StartAsync(Project, command, default);
        Assert.Equal(PlanningStatus.Success, replay.Status);
        Assert.Equal(first.Value.Job.Id, replay.Value!.Job.Id);
        Assert.Equal(1, harness.Compute.Runs);

        var reused = await harness.Service.StartAsync(Project, command with { Seed = 99 }, default);
        Assert.Equal(PlanningStatus.Conflict, reused.Status);
        Assert.Equal("IDEMPOTENCY_KEY_REUSED", reused.Code);
    }

    [Fact]
    public async Task Stale_or_missing_inputs_and_bad_keys_are_rejected_before_any_compute()
    {
        var harness = new Harness();
        Assert.Equal(PlanningStatus.StaleInputs,
            (await harness.Service.StartAsync(Project, harness.Command("key-stale-01") with { ExpectedLandRevisionId = Guid.NewGuid() }, default)).Status);
        Assert.Equal(PlanningStatus.ValidationFailed,
            (await harness.Service.StartAsync(Project, harness.Command("bad key!"), default)).Status);
        harness.Lands.Current = null;
        Assert.Equal(PlanningStatus.InputsMissing,
            (await harness.Service.StartAsync(Project, harness.Command("key-missing-1"), default)).Status);
        Assert.Equal(0, harness.Compute.Runs);
    }

    [Fact]
    public async Task Unsuccessful_generation_is_recorded_truthfully_without_candidates()
    {
        var harness = new Harness();
        harness.Compute.Outcome = GenerationOutcomes.NeedsReview;
        var result = await harness.Service.StartAsync(Project, harness.Command("key-review-1"), default);
        Assert.Equal(PlanningStatus.GenerationUnsuccessful, result.Status);
        Assert.Equal("REGULATORY_EVIDENCE_MISSING", result.Code);
        Assert.Empty(result.Value!.Candidates);
        Assert.Equal(GenerationJobStatus.Failed, harness.Jobs.Completed!.Status);
    }

    [Fact]
    public async Task Dependency_failure_marks_the_job_failed_and_maps_to_unavailable()
    {
        var harness = new Harness();
        harness.Compute.Failure = new DependencyFailureException("python", DependencyFailureKind.Timeout);
        var result = await harness.Service.StartAsync(Project, harness.Command("key-timeout-1"), default);
        Assert.Equal(PlanningStatus.DependencyTimeout, result.Status);
        Assert.Equal(GenerationOutcomes.Unavailable, harness.Jobs.Completed!.Outcome);
    }

    [Fact]
    public async Task Other_users_are_denied_without_touching_jobs()
    {
        var harness = new Harness(authorized: false);
        Assert.Equal(PlanningStatus.NotFound, (await harness.Service.StartAsync(Project, harness.Command("key-denied-1"), default)).Status);
        Assert.Null(harness.Jobs.Started);
    }

    [Fact]
    public async Task Saving_refuses_candidates_that_fail_server_revalidation()
    {
        var harness = new Harness();
        var generated = await harness.Service.StartAsync(Project, harness.Command("key-save-0001"), default);
        harness.Compute.PlanValid = false;
        var save = new PlanSaveService(harness.Access, harness.Jobs, harness.Lands, harness.Requirements, harness.Policies,
            harness.Compute, harness.Plans, TimeProvider.System);
        var result = await save.SaveCandidateAsync(Project, generated.Value!.Job.Id, generated.Value.Candidates[0].Id, new(null), default);
        Assert.Equal(PlanningStatus.ValidationFailed, result.Status);
        Assert.Null(harness.Plans.Created);

        harness.Compute.PlanValid = true;
        result = await save.SaveCandidateAsync(Project, generated.Value.Job.Id, generated.Value.Candidates[0].Id, new(null), default);
        Assert.Equal(PlanningStatus.Success, result.Status);
        Assert.Equal(PlanningSchemas.SyntheticEvidenceStatus, result.Value!.Validation.RegulatoryEvidenceStatus);
        Assert.False(result.Value.Validation.HasBlockingIssues);
        Assert.Equal(1, result.Value.VersionNumber);
    }

    [Fact]
    public async Task Selecting_a_saved_layout_again_reopens_the_same_plan()
    {
        var harness = new Harness();
        var generated = (await harness.Service.StartAsync(Project, harness.Command("key-reopen-001"), default)).Value!;
        var saved = new SavedRevisions();
        var save = new PlanSaveService(harness.Access, harness.Jobs, harness.Lands, harness.Requirements, harness.Policies,
            harness.Compute, harness.Plans, TimeProvider.System, saved: saved);
        var first = (await save.SaveCandidateAsync(Project, generated.Job.Id, generated.Candidates[0].Id, new(null), default)).Value!;
        saved.Head = first;

        var again = await save.SaveCandidateAsync(Project, generated.Job.Id, generated.Candidates[0].Id, new(null), default);

        Assert.Equal(PlanningStatus.Success, again.Status);
        Assert.Equal(first.RevisionId, again.Value!.RevisionId);
        Assert.Equal(1, harness.Plans.Writes);
    }

    private sealed class SavedRevisions : IPlanRevisionStore
    {
        public PlanRevisionSnapshot? Head { get; set; }
        public Task<PlanRevisionSnapshot?> GetAsync(Guid projectId, Guid planId, Guid revisionId, CancellationToken token) => Task.FromResult(Head);
        public Task<PlanRevisionSnapshot?> GetCurrentAsync(Guid projectId, Guid planId, CancellationToken token) =>
            Task.FromResult(Head?.PlanId == planId ? Head : null);
        public Task<IReadOnlyList<PlanRevisionSnapshot>> GetHistoryAsync(Guid projectId, Guid planId, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<PlanRevisionSnapshot>>([]);
        public Task<AppendRevisionResult> TryAppendAtomicallyAsync(Guid expected, PlanRevisionSnapshot proposed, CancellationToken token) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void Apply_resolved_setbacks_updates_per_edge_distances_without_mutating_unmatched_lengths()
    {
        var ev = GenerationService.SyntheticEvidence(Land(), Policy());
        var updated = GenerationService.ApplyResolvedSetbacks(ev, [4.5, 1.5, 3.0, 1.5]);
        Assert.Equal([4.5, 1.5, 3.0, 1.5], updated.Constraints.Select(c => c.DistanceM).ToArray());

        var unchanged = GenerationService.ApplyResolvedSetbacks(ev, [1.0, 2.0]);
        Assert.Same(ev, unchanged);
    }

    [Fact]
    public async Task Compare_alternatives_requires_succeeded_job_and_returns_projection()
    {
        var harness = new Harness();
        var generated = await harness.Service.StartAsync(Project, harness.Command("key-cmp-0001"), default);
        var compared = await harness.Service.CompareAlternativesAsync(Project, generated.Value!.Job.Id, default);
        Assert.Equal(PlanningStatus.Success, compared.Status);
        Assert.Equal(generated.Value.Job.Id, compared.Value!.JobId);
    }

    [Fact]
    public async Task Manual_plan_creation_requires_valid_geometry_and_persists_server_validated_revision()
    {
        var harness = new Harness();
        var save = new PlanSaveService(harness.Access, harness.Jobs, harness.Lands, harness.Requirements, harness.Policies,
            harness.Compute, harness.Plans, TimeProvider.System);
        var geometry = new PlanGeometryDto
        {
            SchemaVersion = GeometrySchemaInfo.DraftVersion,
            ProjectId = Project,
            PlanId = Guid.NewGuid(),
            LandRevisionId = harness.Lands.Current!.Id,
            RequirementsRevisionId = harness.Requirements.Current!.Id,
            CoordinateSystem = harness.Lands.Current.Land.CoordinateSystem,
            Floors = [new FloorDto { Id = Guid.NewGuid(), Level = 0, Rooms = [], Walls = [], Openings = [] }],
        };

        harness.Compute.PlanValid = false;
        var rejected = await save.CreateManualPlanAsync(Project, new CreateManualPlanCommand(geometry, "Manual draft"), default);
        Assert.Equal(PlanningStatus.ValidationFailed, rejected.Status);
        Assert.Equal("MANUAL_PLAN_VALIDATION_FAILED", rejected.Code);
        Assert.Null(harness.Plans.Created);

        harness.Compute.PlanValid = true;
        var created = await save.CreateManualPlanAsync(Project, new CreateManualPlanCommand(geometry, "Manual draft"), default);
        Assert.Equal(PlanningStatus.Success, created.Status);
        Assert.NotNull(harness.Plans.Created);
        Assert.Equal(1, created.Value!.VersionNumber);
        Assert.Equal("Manual draft", created.Value.ChangeSummary);
        Assert.NotEqual(geometry.PlanId, created.Value.PlanId);
    }

    [Fact]
    public void Residential_v2_supports_extended_rooms_additional_spaces_and_multifloor()
    {
        var policy = new GenerationPolicy("syn-v2", "DEVELOPMENT ONLY", new Dictionary<string, RoomDimensionsDto>
        {
            ["bedroom"] = new() { MinWidthM = 3.0, MinDepthM = 3.0 },
            ["livingRoom"] = new() { MinWidthM = 4.0, MinDepthM = 3.0 },
            ["kitchen"] = new() { MinWidthM = 2.5, MinDepthM = 2.5 },
            ["bathroom"] = new() { MinWidthM = 2.0, MinDepthM = 2.0 },
            ["diningRoom"] = new() { MinWidthM = 3.0, MinDepthM = 2.8 },
            ["study"] = new() { MinWidthM = 2.4, MinDepthM = 2.4 },
            ["veranda"] = new() { MinWidthM = 3.0, MinDepthM = 1.5 },
            ["staircase"] = new() { MinWidthM = 2.4, MinDepthM = 2.4 },
        }, PlanningSchemas.EvidenceModeSynthetic, 1.0, "syn-1");

        var requirement = new RequirementRevision(Guid.NewGuid(), Project, 1, "requirements/1", GenerationSchemas.ResidentialRoomCatalogue,
            new RequirementContent(2,
                [new RoomCount("bedroom", 2), new RoomCount("livingRoom", 1), new RoomCount("kitchen", 1),
                 new RoomCount("bathroom", 2), new RoomCount("diningRoom", 1)],
                [new AdditionalSpaceSelection("veranda", null), new AdditionalSpaceSelection("study", null)]),
            DateTimeOffset.UtcNow);

        var (program, code) = GenerationService.BuildRoomProgram(requirement, policy);
        Assert.NotNull(program);
        Assert.Equal("", code);
        Assert.Equal(2, program.EffectiveFloorCount);
        Assert.Contains(program.Rooms, r => r.RoomType == "diningRoom" && r.AssignedFloorLevel == 0);
        Assert.Contains(program.Rooms, r => r.RoomType == "veranda" && r.AssignedFloorLevel == 0);
        Assert.Contains(program.Rooms, r => r.RoomType == "study" && r.AssignedFloorLevel == 1);
        Assert.Contains(program.Rooms, r => r.RoomType == "staircase" && r.AssignedFloorLevel == 0);
        Assert.Contains(program.Rooms, r => r.RoomType == "staircase" && r.AssignedFloorLevel == 1);
    }

    [Fact]
    public async Task Area_check_uses_the_setbacks_and_footprint_limit_of_the_envelope_generation_uses()
    {
        var harness = new Harness();
        harness.Compute.Limits = new EnvelopeLimits([3, 3, 1, 3], 500);
        var service = new GenerationService(harness.Access, harness.Lands, harness.Requirements, harness.Policies,
            new PolicyRegulatoryEvidenceProvider(), harness.Jobs, harness.Compute, TimeProvider.System, null, null, new FakeV3Context());

        var allowed = await service.AssessFeasibilityAsync(Project, new AssessFeasibilityCommand(), default);
        Assert.Equal(FeasibilityStatuses.Feasible, allowed.Value!.Status);
        Assert.Equal([3, 3, 1, 3], harness.Compute.LastFeasibilityInput!.RegulatoryEvidence.Constraints.Select(c => c.DistanceM));

        // The rooms fit between the setbacks but exceed the largest footprint (plot coverage), so it is not "large enough".
        harness.Compute.Limits = new EnvelopeLimits([3, 3, 1, 3], 10);
        var capped = await service.AssessFeasibilityAsync(Project, new AssessFeasibilityCommand(), default);
        Assert.Equal(FeasibilityStatuses.Infeasible, capped.Value!.Status);
        Assert.Contains(capped.Value.Diagnostics, d => d.Code == "BUILDABLE_AREA_INSUFFICIENT");
    }

    /// <summary>Like the real provider, which reads through one DbContext, it refuses a second call while one is running.</summary>
    private sealed class FakeV3Context : IV3GenerationContextProvider
    {
        private int running;
        public int Calls { get; private set; }

        public async Task<V3GenerationContext?> GetAsync(GenerationInputDto input, CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref running, 1) == 1)
                throw new InvalidOperationException("A second operation was started on this context instance.");
            Calls++;
            await Task.Delay(5, cancellationToken);
            Interlocked.Exchange(ref running, 0);
            return new V3GenerationContext(
                new SiteContextV3Dto(null, "USER_ESTIMATED", ["FRONT", "FRONT", "SIDE", "FRONT"], [], []),
                new RegulationContextV3Dto("SYNTH", new DateOnly(2026, 1, 1), null, "RESIDENTIAL", null, null, []),
                new DesignInputsV3Dto(null, null, null));
        }
    }

    [Fact]
    public async Task Capacity_reads_the_envelope_once_for_all_its_parallel_probes()
    {
        var harness = new Harness();
        harness.Compute.Limits = new EnvelopeLimits([3, 3, 1, 3], 500);
        var context = new FakeV3Context();
        var catalogue = new RequirementCatalogue(GenerationSchemas.RoomCatalogue, "requirements/1", new RequirementCountBounds(1, 1),
            [new RoomCountPolicy("bedroom", new RequirementCountBounds(1, 4), true), new RoomCountPolicy("kitchen", new RequirementCountBounds(1, 3), true)],
            [], [], null, false);
        var service = new GenerationService(harness.Access, harness.Lands, harness.Requirements, harness.Policies,
            new PolicyRegulatoryEvidenceProvider(), harness.Jobs, harness.Compute, TimeProvider.System, null, null, context, null, new FakeCatalogue(catalogue));

        var result = await service.CapacityAsync(Project, new CapacityCommand(1, GenerationSchemas.RoomCatalogue,
            [new PreviewRoomCount("bedroom", 2), new PreviewRoomCount("kitchen", 1)], []), default);

        Assert.Equal(PlanningStatus.Success, result.Status);
        Assert.Equal(1, context.Calls);
    }

    [Fact]
    public async Task Standalone_feasibility_and_async_queued_generation_work_end_to_end()
    {
        var harness = new Harness();
        var feasibility = await harness.Service.AssessFeasibilityAsync(Project, new AssessFeasibilityCommand(), default);
        Assert.Equal(PlanningStatus.Success, feasibility.Status);
        Assert.Equal(FeasibilityStatuses.Feasible, feasibility.Value!.Status);
        Assert.True(feasibility.Value.RequiredAreaM2 > 0);

        var queuedList = new List<GenerationWorkItem>();
        var queue = new CapturingQueue(queuedList);
        var asyncService = new GenerationService(harness.Access, harness.Lands, harness.Requirements, harness.Policies,
            new PolicyRegulatoryEvidenceProvider(), harness.Jobs, harness.Compute, TimeProvider.System, queue);

        var queued = await asyncService.StartAsync(Project, harness.Command("key-async-1") with { Async = true }, default);
        Assert.Equal(PlanningStatus.Success, queued.Status);
        Assert.Equal(GenerationJobStatus.Queued, queued.Value!.Job.Status);
        Assert.Empty(queued.Value.Candidates);
        Assert.Single(queuedList);

        var executed = await asyncService.ExecuteQueuedAsync(queuedList[0], default);
        Assert.Equal(PlanningStatus.Success, executed.Status);
        Assert.Equal(GenerationJobStatus.Succeeded, executed.Value!.Job.Status);
        Assert.Equal(3, executed.Value.Candidates.Count);
    }

    [Fact]
    public void ResolveExpectedRoomCounts_includes_additional_spaces_consistently()
    {
        var policy = new GenerationPolicy("syn-v2", "DEVELOPMENT ONLY", new Dictionary<string, RoomDimensionsDto>
        {
            ["bedroom"] = new() { MinWidthM = 3.0, MinDepthM = 3.0 },
            ["livingRoom"] = new() { MinWidthM = 4.0, MinDepthM = 3.0 },
            ["kitchen"] = new() { MinWidthM = 2.5, MinDepthM = 2.5 },
            ["bathroom"] = new() { MinWidthM = 2.0, MinDepthM = 2.0 },
            ["diningRoom"] = new() { MinWidthM = 3.0, MinDepthM = 2.8 },
            ["veranda"] = new() { MinWidthM = 3.0, MinDepthM = 1.5 },
            ["staircase"] = new() { MinWidthM = 2.4, MinDepthM = 2.4 },
        }, PlanningSchemas.EvidenceModeSynthetic, 1.0, "syn-1");
        var requirement = new RequirementRevision(Guid.NewGuid(), Project, 1, "requirements/1", GenerationSchemas.ResidentialRoomCatalogue,
            new RequirementContent(2,
                [new RoomCount("bedroom", 2), new RoomCount("livingRoom", 1), new RoomCount("kitchen", 1), new RoomCount("bathroom", 1)],
                [new AdditionalSpaceSelection("veranda", null), new AdditionalSpaceSelection("diningRoom", null)]),
            DateTimeOffset.UtcNow);

        var counts = PlanSaveService.ResolveExpectedRoomCounts(requirement, policy);
        Assert.Equal(2, counts["bedroom"]);
        Assert.Equal(1, counts["veranda"]);
        Assert.Equal(1, counts["diningRoom"]);
        Assert.False(counts.ContainsKey("staircase"));
    }

    [Fact]
    public async Task Queued_job_unexpected_exception_marks_job_failed_instead_of_leaving_running()
    {
        var harness = new Harness();
        harness.Compute.Failure = new InvalidOperationException("Unexpected internal failure");
        var queuedList = new List<GenerationWorkItem>();
        var queue = new CapturingQueue(queuedList);
        var asyncService = new GenerationService(harness.Access, harness.Lands, harness.Requirements, harness.Policies,
            new PolicyRegulatoryEvidenceProvider(), harness.Jobs, harness.Compute, TimeProvider.System, queue);

        var queued = await asyncService.StartAsync(Project, harness.Command("key-async-err") with { Async = true }, default);
        Assert.Equal(GenerationJobStatus.Queued, queued.Value!.Job.Status);

        await Assert.ThrowsAsync<InvalidOperationException>(() => asyncService.ExecuteQueuedAsync(queuedList[0], default));
        var stored = await harness.Jobs.GetAsync(Project, queued.Value.Job.Id, default);
        Assert.NotNull(stored);
        Assert.Equal(GenerationJobStatus.Failed, stored!.Status);
        Assert.Equal("GENERATION_EXECUTION_FAILED", stored.ReasonCode);
    }

    private sealed class CapturingQueue(List<GenerationWorkItem> items) : IGenerationJobQueue
    {
        public void Enqueue(GenerationWorkItem item) => items.Add(item);
        public async IAsyncEnumerable<GenerationWorkItem> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private static GenerationPolicy Policy() => new("synthetic-policy", "DEVELOPMENT ONLY",
        new Dictionary<string, RoomDimensionsDto>
        {
            ["bedroom"] = new() { MinWidthM = 3, MinDepthM = 3 },
            ["kitchen"] = new() { MinWidthM = 2.5, MinDepthM = 2.5 },
        }, PlanningSchemas.EvidenceModeSynthetic, 1, "synthetic-captain-v1");

    private static RequirementRevision Requirement(params (string Type, int Count)[] rooms) =>
        new(Guid.NewGuid(), Project, 1, "requirements/1", "synthetic-fixture-v1",
            new RequirementContent(1, rooms.Select(r => new RoomCount(r.Type, r.Count))), DateTimeOffset.UtcNow);

    private static LandRevision Land() => new(Guid.NewGuid(), Project, 1, new MetricLandDto
    {
        SchemaVersion = PlanningSchemas.MetricLand,
        CoordinateSystem = new CoordinateSystemDto { Type = "localCartesian", Unit = "m", Origin = new() { X = 0, Y = 0 }, XDirection = "right", YDirection = "up" },
        Boundary = new PolygonBoundaryDto { Exterior = new[] { (0d, 0d), (12d, 0d), (12d, 10d), (0d, 10d), (0d, 0d) }.Select(p => new CoordinatePointDto { X = p.Item1, Y = p.Item2 }).ToArray() },
    }, 120, 4, null, Actor, DateTimeOffset.UtcNow);

    private sealed class FakeCatalogue(RequirementCatalogue catalogue) : IRequirementCatalogueProvider
    {
        public Task<RequirementCatalogue?> GetForProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
            Task.FromResult<RequirementCatalogue?>(catalogue);
    }

    [Fact]
    public async Task Generation_is_refused_when_the_requirements_do_not_fit_the_land()
    {
        var harness = new Harness();
        harness.Compute.BuildableArea = 10; // two bedrooms and a kitchen need 24.25 m²
        var result = await harness.Service.StartAsync(Project, harness.Command("key-infeasible-1"), default);
        Assert.Equal(PlanningStatus.ValidationFailed, result.Status);
        Assert.Equal("REQUIREMENTS_INFEASIBLE", result.Code);
        Assert.Equal(0, harness.Compute.Runs);
    }

    [Fact]
    public void Staircases_and_balconies_need_more_than_one_floor()
    {
        Assert.Equal(["REQUIRES_UPPER_FLOOR", "REQUIRES_MULTIPLE_FLOORS"],
            GenerationService.DependencyIssues(1, [("balcony", 1), ("staircase", 1), ("bedroom", 3)]).Select(d => d.Code).ToArray());
        Assert.Empty(GenerationService.DependencyIssues(2, [("balcony", 1), ("staircase", 1)]));
        Assert.Empty(GenerationService.DependencyIssues(1, [("balcony", 0)]));
    }

    [Fact]
    public async Task Capacity_locks_what_no_longer_fits_and_keeps_what_does()
    {
        var harness = new Harness();
        harness.Compute.BuildableArea = 30; // 2 bedrooms + kitchen = 24.25 m²: one more bedroom (9 m²) does not fit, one more kitchen (6.25 m²) does not either
        var catalogue = new RequirementCatalogue(GenerationSchemas.RoomCatalogue, "requirements/1", new RequirementCountBounds(1, 1),
            [new RoomCountPolicy("bedroom", new RequirementCountBounds(1, 4), true), new RoomCountPolicy("kitchen", new RequirementCountBounds(1, 2), true),
             new RoomCountPolicy("bathroom", new RequirementCountBounds(0, 2), false), new RoomCountPolicy("garage", new RequirementCountBounds(0, 1), false)],
            [], [], null, false);
        var service = new GenerationService(harness.Access, harness.Lands, harness.Requirements, harness.Policies,
            new PolicyRegulatoryEvidenceProvider(), harness.Jobs, harness.Compute, TimeProvider.System, null, null, null, null, new FakeCatalogue(catalogue));

        var result = await service.CapacityAsync(Project, new CapacityCommand(1, GenerationSchemas.RoomCatalogue,
            [new PreviewRoomCount("bedroom", 2), new PreviewRoomCount("kitchen", 1)], []), default);

        Assert.Equal(PlanningStatus.Success, result.Status);
        var capacity = result.Value!;
        Assert.Equal("FEASIBLE", capacity.Status);
        Assert.Equal(24.25, capacity.RequiredAreaM2!.Value, 2);
        Assert.Equal(5.75, capacity.RemainingAreaM2!.Value, 2);
        var bedroom = capacity.Rooms.Single(r => r.RoomType == "bedroom");
        Assert.False(bedroom.CanAdd);
        Assert.Equal("NO_SPACE_LEFT", bedroom.ReasonCode);
        Assert.Equal(2, bedroom.MaxFeasible);
        Assert.False(capacity.Rooms.Single(r => r.RoomType == "bathroom").Supported); // the test policy has no bathroom size: never invented
        var garage = capacity.Rooms.Single(r => r.RoomType == "garage");
        Assert.False(garage.Supported); // no area policy: never invented
        Assert.Equal("UNSUPPORTED_ROOM_TYPE", garage.ReasonCode);
    }

    [Fact]
    public async Task Capacity_offers_a_selection_that_fits_when_the_request_does_not()
    {
        var harness = new Harness();
        harness.Compute.BuildableArea = 20;
        var catalogue = new RequirementCatalogue(GenerationSchemas.RoomCatalogue, "requirements/1", new RequirementCountBounds(1, 1),
            [new RoomCountPolicy("bedroom", new RequirementCountBounds(1, 4), true), new RoomCountPolicy("kitchen", new RequirementCountBounds(1, 2), true)],
            [], [], null, false);
        var service = new GenerationService(harness.Access, harness.Lands, harness.Requirements, harness.Policies,
            new PolicyRegulatoryEvidenceProvider(), harness.Jobs, harness.Compute, TimeProvider.System, null, null, null, null, new FakeCatalogue(catalogue));

        var result = await service.CapacityAsync(Project, new CapacityCommand(1, GenerationSchemas.RoomCatalogue,
            [new PreviewRoomCount("bedroom", 3), new PreviewRoomCount("kitchen", 1)], []), default); // 33.25 m² > 20

        Assert.Equal("INFEASIBLE", result.Value!.Status);
        Assert.All(result.Value.Rooms, r => Assert.False(r.CanAdd));
        var fits = Assert.Single(result.Value.Alternatives.Where(a => a.Kind == "ROOM"));
        Assert.Equal(1, fits.Rooms.Single(r => r.RoomType == "bedroom").Count);
    }

    private static GenerationService LayoutService(Harness harness, IV3GenerationContextProvider? context)
    {
        var catalogue = new RequirementCatalogue(GenerationSchemas.RoomCatalogue, "requirements/1", new RequirementCountBounds(1, 1),
            [new RoomCountPolicy("bedroom", new RequirementCountBounds(1, 4), true), new RoomCountPolicy("kitchen", new RequirementCountBounds(1, 2), true)],
            [], [], null, false);
        return new GenerationService(harness.Access, harness.Lands, harness.Requirements, harness.Policies,
            new PolicyRegulatoryEvidenceProvider(), harness.Jobs, harness.Compute, TimeProvider.System, null, null, context, null, new FakeCatalogue(catalogue));
    }

    private static CapacityCommand Selection(int bedrooms) => new(1, GenerationSchemas.RoomCatalogue,
        [new PreviewRoomCount("bedroom", bedrooms), new PreviewRoomCount("kitchen", 1)], []);

    [Fact]
    public async Task Layout_check_reports_a_programme_the_engine_can_actually_draw_without_saving_anything()
    {
        var harness = new Harness();
        var result = await LayoutService(harness, new FakeV3Context()).LayoutCheckAsync(Project, Selection(2), default);

        Assert.Equal(LayoutChecks.Verified, result.Value!.Geometry);
        Assert.Equal(3, result.Value.Layouts);
        Assert.Empty(result.Value.Alternatives);
        Assert.Null(harness.Jobs.Started);
    }

    [Fact]
    public async Task Layout_check_offers_only_changes_the_engine_has_drawn_when_enough_area_is_not_enough()
    {
        var harness = new Harness();
        harness.Compute.Fits = input => input.RoomProgram.Rooms.Count(r => r.RoomType == "bedroom") < 2;

        var result = await LayoutService(harness, new FakeV3Context()).LayoutCheckAsync(Project, Selection(3), default);

        Assert.Equal(LayoutChecks.Infeasible, result.Value!.Geometry);
        var fits = Assert.Single(result.Value.Alternatives);
        Assert.Equal(1, fits.Rooms.Single(r => r.RoomType == "bedroom").Count);
    }

    [Fact]
    public async Task Layout_check_says_not_checked_when_the_engine_cannot_be_asked()
    {
        var harness = new Harness();
        var result = await LayoutService(harness, null).LayoutCheckAsync(Project, Selection(2), default);

        Assert.Equal(LayoutChecks.NotChecked, result.Value!.Geometry);
        Assert.Equal(0, harness.Compute.Runs);
    }

    private sealed class FakeStamps : IPlanningInputStampStore
    {
        public PlanningInputStamp? Stored { get; set; }
        public Task<PlanningInputStamp?> ForJobAsync(Guid projectId, Guid jobId, CancellationToken token) => Task.FromResult(Stored);
        public Task<PlanningInputStamp?> ForPlanAsync(Guid projectId, Guid planId, CancellationToken token) => Task.FromResult(Stored);
    }

    private sealed class EnvelopeResolver : IApplicableRegulatoryConstraintResolver
    {
        public Task<ResolvedRegulatoryProfile> ResolveAsync(Guid projectId, LandRevision land, GenerationPolicy? policy,
            CancellationToken cancellationToken, int floorCount = 1) =>
            Task.FromResult(new ResolvedRegulatoryProfile(null, [3, 2, 1, 1], "synthetic"));
    }

    private sealed class NoRevisions : IPlanRevisionStore
    {
        public Task<PlanRevisionSnapshot?> GetAsync(Guid projectId, Guid planId, Guid revisionId, CancellationToken token) => Task.FromResult<PlanRevisionSnapshot?>(null);
        public Task<PlanRevisionSnapshot?> GetCurrentAsync(Guid projectId, Guid planId, CancellationToken token) => Task.FromResult<PlanRevisionSnapshot?>(null);
        public Task<IReadOnlyList<PlanRevisionSnapshot>> GetHistoryAsync(Guid projectId, Guid planId, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<PlanRevisionSnapshot>>([]);
        public Task<AppendRevisionResult> TryAppendAtomicallyAsync(Guid expected, PlanRevisionSnapshot proposed, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private static PlanCurrencyService Currency(Harness harness, FakeStamps stamps) => new(harness.Lands, harness.Requirements,
        harness.Policies, harness.Compute, new EnvelopeResolver(), new NoRevisions(), harness.Jobs, stamps, new FakeV3Context());


    [Fact]
    public async Task A_north_that_is_no_longer_assumed_does_not_outdate_layouts()
    {
        var context = (await new FakeV3Context().GetAsync(null!, default))!;
        var assumedUp = context with { Site = context.Site with { NorthBearingDeg = 0.0 } };
        var unknown = context with { Site = context.Site with { NorthBearingDeg = null } };
        var turned = context with { Site = context.Site with { NorthBearingDeg = 45.0 } };

        Assert.Empty(PlanningInputStamp.Of(assumedUp).Differences(PlanningInputStamp.Of(unknown)));
        Assert.Contains(PlanCurrencyReasons.SiteContext, PlanningInputStamp.Of(unknown).Differences(PlanningInputStamp.Of(turned)));
    }
    [Fact]
    public async Task A_gate_on_a_side_outdates_layouts_but_no_gate_leaves_existing_stamps_unchanged()
    {
        var context = (await new FakeV3Context().GetAsync(null!, default))!;
        var none = context with { Site = context.Site with { GateEdges = null } };
        var empty = context with { Site = context.Site with { GateEdges = [] } };
        var gated = context with { Site = context.Site with { GateEdges = [1] } };
        var otherSide = context with { Site = context.Site with { GateEdges = [2] } };

        Assert.Empty(PlanningInputStamp.Of(none).Differences(PlanningInputStamp.Of(empty)));
        Assert.Contains(PlanCurrencyReasons.SiteContext, PlanningInputStamp.Of(none).Differences(PlanningInputStamp.Of(gated)));
        Assert.Contains(PlanCurrencyReasons.SiteContext, PlanningInputStamp.Of(gated).Differences(PlanningInputStamp.Of(otherSide)));
    }

    private static async Task<PlanningInputStamp> StampNowAsync() =>
        PlanningInputStamp.Of((await new FakeV3Context().GetAsync(null!, default))!);

    [Fact]
    public async Task A_run_stays_current_until_roles_rules_or_the_envelope_change()
    {
        var harness = new Harness();
        var job = (await harness.Service.StartAsync(Project, harness.Command("key-currency-01"), default)).Value!.Job;
        var stamps = new FakeStamps { Stored = await StampNowAsync() };
        var currency = Currency(harness, stamps);

        Assert.True((await currency.ForJobAsync(Project, job.Id, default))!.Current);
        Assert.Equal([3, 2, 1, 1], harness.Compute.LastPlanCheck!.SetbackDistancesM!); // never the flat sample setback

        stamps.Stored = stamps.Stored! with { Roles = "made-with-other-roles" };
        Assert.Equal([PlanCurrencyReasons.BoundaryRoles], (await currency.ForJobAsync(Project, job.Id, default))!.Reasons);

        stamps.Stored = (await StampNowAsync()) with { Rules = "made-with-older-rules" };
        Assert.Equal([PlanCurrencyReasons.Rules], (await currency.ForJobAsync(Project, job.Id, default))!.Reasons);

        // A run from before stamps were kept is still checked against today's envelope.
        stamps.Stored = null;
        harness.Compute.EnvelopeFinding = "ROOM_OUTSIDE_BUILDABLE_AREA";
        Assert.Equal([PlanCurrencyReasons.OutsideEnvelope], (await currency.ForJobAsync(Project, job.Id, default))!.Reasons);
    }

    [Fact]
    public async Task New_land_or_requirement_revisions_make_a_run_outdated()
    {
        var harness = new Harness();
        var job = (await harness.Service.StartAsync(Project, harness.Command("key-currency-02"), default)).Value!.Job;
        var currency = Currency(harness, new FakeStamps());
        harness.Requirements.Current = null;

        var state = await currency.ForJobAsync(Project, job.Id, default);

        Assert.False(state!.Current);
        Assert.Equal([PlanCurrencyReasons.Requirements], state.Reasons);
    }

    [Fact]
    public async Task Selecting_an_outdated_alternative_is_refused_and_nothing_is_saved()
    {
        var harness = new Harness();
        var generated = (await harness.Service.StartAsync(Project, harness.Command("key-currency-03"), default)).Value!;
        var stamps = new FakeStamps { Stored = (await StampNowAsync()) with { Roles = "made-with-other-roles" } };
        var save = new PlanSaveService(harness.Access, harness.Jobs, harness.Lands, harness.Requirements, harness.Policies,
            harness.Compute, harness.Plans, TimeProvider.System, null, Currency(harness, stamps));

        var result = await save.SaveCandidateAsync(Project, generated.Job.Id, generated.Candidates[0].Id, new(null), default);

        Assert.Equal(PlanningStatus.StaleInputs, result.Status);
        Assert.Equal(PlanCurrency.StaleCode, result.Code);
        Assert.Null(harness.Plans.Created);
    }

    private sealed class Harness
    {
        public FakeLands Lands { get; } = new();
        public FakeRequirements Requirements { get; } = new();
        public FakeJobs Jobs { get; } = new();
        public FakeCompute Compute { get; } = new();
        public FakePlans Plans { get; } = new();
        public FakePolicies Policies { get; } = new();
        public PlanningAccess Access { get; }
        public GenerationService Service { get; }

        public Harness(bool authorized = true)
        {
            Lands.Current = Land();
            Requirements.Current = Requirement(("bedroom", 2), ("kitchen", 1));
            Access = new PlanningAccess(new User(), new Authorization(authorized));
            Service = new GenerationService(Access, Lands, Requirements, Policies, new PolicyRegulatoryEvidenceProvider(), Jobs, Compute, TimeProvider.System);
        }

        public StartGenerationCommand Command(string key) => new(key, Lands.Current?.Id ?? Guid.NewGuid(), Requirements.Current!.Id, null);
    }

    private sealed class User : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId => Actor;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public Guid GetRequiredUserId() => Actor;
    }

    private sealed class Authorization(bool authorized) : IProjectAuthorizationPort
    {
        public Task<ProjectAuthorizationResult> AuthorizeOwnerAsync(Guid projectId, Guid actorId, CancellationToken token) =>
            Task.FromResult(authorized
                ? new ProjectAuthorizationResult(ProjectAuthorizationStatus.Authorized, new ProjectAuthorizationSnapshot(projectId, actorId, new AuthorizationVersion(3)))
                : new ProjectAuthorizationResult(ProjectAuthorizationStatus.Denied));
    }

    [Fact]
    public async Task Land_submit_computes_perimeter_and_forwards_previous_frame_anchor()
    {
        var lands = new FakeLands
        {
            Current = Land() with
            {
                FrameJson = """{"frame":{"frameId":"00000000-0000-0000-0000-000000000000","crs":"EPSG:5235","anchor":[500100,500200]},"edges":[{"edgeId":"11111111-1111-1111-1111-111111111111","start":[0,0],"end":[12,0],"lengthM":12,"gridBearingDeg":90,"role":"UNASSIGNED","parentEdgeId":null}]}""",
            },
        };
        var compute = new FakeCompute();
        var access = new PlanningAccess(new User(), new Authorization(true));
        var service = new LandService(access, lands, compute, new FakeSurveys(), TimeProvider.System);
        var exterior = new[]
        {
            new CoordinatePointDto { X = 0, Y = 0 },
            new CoordinatePointDto { X = 12, Y = 0 },
            new CoordinatePointDto { X = 12, Y = 10 },
            new CoordinatePointDto { X = 0, Y = 10 },
        };

        var result = await service.SubmitAsync(Project, new SubmitLandCommand(exterior, lands.Current.Id, null), CancellationToken.None);

        Assert.Equal(PlanningStatus.Success, result.Status);
        Assert.Equal(44d, result.Value!.PerimeterM);
        Assert.NotNull(compute.LastLandFrameInput);
        Assert.Equal("EPSG:5235", compute.LastLandFrameInput!.PreviousCrs);
        Assert.NotNull(compute.LastLandFrameInput.PreviousAnchor);
        Assert.Equal([500100d, 500200d], compute.LastLandFrameInput.PreviousAnchor!);
        Assert.Single(compute.LastLandFrameInput.PreviousEdges!);
    }

    [Fact]
    public async Task Land_submit_accepts_user_selected_location_and_project_owned_reported_area_without_spoofed_verification()
    {
        var surveyId = Guid.NewGuid();
        var surveys = new FakeSurveys();
        surveys.AddOwned(Project, surveyId, Actor);
        var reviews = new FakeSurveyReviews();
        var lands = new FakeLands();
        var service = new LandService(new PlanningAccess(new User(), new Authorization(true)), lands, new FakeCompute(), surveys, TimeProvider.System, reviews);
        var exterior = new[]
        {
            new CoordinatePointDto { X = 0, Y = 0 },
            new CoordinatePointDto { X = 12, Y = 0 },
            new CoordinatePointDto { X = 12, Y = 10 },
            new CoordinatePointDto { X = 0, Y = 10 },
        };

        // Client cannot claim geocoding verification or manually reviewed status without review evidence.
        var verifiedSpoof = await service.SubmitAsync(Project, new SubmitLandCommand(exterior, null, surveyId,
            Location: new LandLocationInput("LK-1100", "Colombo", 6.9271, 79.8612, "GeocodingProvider", "Verified", "Nominatim", DateTimeOffset.UtcNow)), CancellationToken.None);
        Assert.Equal(PlanningStatus.ValidationFailed, verifiedSpoof.Status);
        Assert.Equal("LAND_LOCATION_VERIFICATION_FORBIDDEN", verifiedSpoof.Code);

        var unreviewedClaim = await service.SubmitAsync(Project, new SubmitLandCommand(exterior, null, surveyId,
            ReportedArea: new ReportedLandAreaInput(1500, "FT2", surveyId, 1, "Lot A", "ManuallyReviewed")), CancellationToken.None);
        Assert.Equal(PlanningStatus.ValidationFailed, unreviewedClaim.Status);
        Assert.Equal("REPORTED_AREA_REVIEW_EVIDENCE_REQUIRED", unreviewedClaim.Code);

        var foreignSurvey = await service.SubmitAsync(Project, new SubmitLandCommand(exterior, null, null,
            ReportedArea: new ReportedLandAreaInput(1500, "FT2", Guid.NewGuid(), 1, "Foreign")), CancellationToken.None);
        Assert.Equal(PlanningStatus.ValidationFailed, foreignSurvey.Status);
        Assert.Equal("REPORTED_AREA_SURVEY_NOT_FOUND", foreignSurvey.Code);

        // With valid review evidence and unverified user-selected location, both persist distinctly from calculated AreaM2.
        reviews.AddReview(surveyId);
        var valid = await service.SubmitAsync(Project, new SubmitLandCommand(exterior, null, surveyId,
            Location: new LandLocationInput("LK-1100", "Colombo", 6.9271, 79.8612, "UserSelected"),
            ReportedArea: new ReportedLandAreaInput(1500, "FT2", surveyId, 1, "Lot A", "ManuallyReviewed")), CancellationToken.None);
        Assert.Equal(PlanningStatus.Success, valid.Status);
        Assert.Equal(120d, valid.Value!.AreaM2);
        Assert.Equal(44d, valid.Value.PerimeterM);
        Assert.NotNull(valid.Value.Location);
        Assert.Equal("Colombo", valid.Value.Location!.LocalityName);
        Assert.Equal(BuildMind.Domain.ValueObjects.Land.LandLocationVerificationStatus.NotVerified, valid.Value.Location.VerificationStatus);
        Assert.NotNull(valid.Value.ReportedArea);
        Assert.Equal(1500d, valid.Value.ReportedArea!.OriginalValue);
        Assert.Equal(1500d * 0.09290304, valid.Value.ReportedArea.AreaM2!.Value, 6);
        Assert.Equal(ReportedAreaReviewStatus.ManuallyReviewed, valid.Value.ReportedArea.ReviewStatus);
    }

    private sealed class FakeSurveys : ISurveyRepository
    {
        private readonly Dictionary<(Guid ProjectId, Guid SurveyId), Survey> _items = [];
        public void AddOwned(Guid projectId, Guid surveyId, Guid actor) =>
            _items[(projectId, surveyId)] = Survey.CreateQueued(surveyId, projectId, actor, Guid.NewGuid(), "survey.pdf", "application/pdf", 1024, new string('a', 64), DateTimeOffset.UtcNow);
        public Task<Survey?> GetAsync(Guid projectId, Guid surveyId, CancellationToken cancellationToken) =>
            Task.FromResult(_items.GetValueOrDefault((projectId, surveyId)));
        public Task<Survey?> AddAsync(Survey survey, CancellationToken cancellationToken) =>
            Task.FromResult<Survey?>(survey);
        public Task<bool> UpdateAsync(Survey survey, long expectedStateVersion, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class FakeSurveyReviews : ISurveyReviewStore
    {
        private readonly Dictionary<Guid, List<SurveyReviewRevision>> _bySurvey = [];
        public void AddReview(Guid surveyId) => _bySurvey[surveyId] =
            [new SurveyReviewRevision(Guid.NewGuid(), Guid.NewGuid(), surveyId, 1, Actor, DateTimeOffset.UtcNow, [], "ok")];
        public Task<IReadOnlyList<SurveyReviewRevision>> ListAsync(Guid projectId, Guid surveyId, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<SurveyReviewRevision>>(_bySurvey.GetValueOrDefault(surveyId) ?? []);
        public Task<ProtectedWriteStatus> AppendAsync(SurveyReviewRevision revision, Guid projectId, long authorizationVersion, CancellationToken token) =>
            Task.FromResult(ProtectedWriteStatus.Written);
    }

    private sealed class FakePolicies : IGenerationPolicyProvider { public GenerationPolicy? Get() => Policy(); }

    private sealed class FakeLands : ILandRevisionStore
    {
        public LandRevision? Current { get; set; }
        public Task<LandRevision?> GetCurrentAsync(Guid projectId, CancellationToken token) => Task.FromResult(Current);
        public Task<LandRevision?> GetAsync(Guid projectId, Guid id, CancellationToken token) => Task.FromResult(Current?.Id == id ? Current : null);
        public Task<ProtectedWriteStatus> TryAppendAsync(LandRevision revision, Guid? expected, long version, CancellationToken token) =>
            Task.FromResult(ProtectedWriteStatus.Written);
    }

    private sealed class FakeRequirements : IRequirementRevisionRepository
    {
        public RequirementRevision? Current { get; set; }
        public Task<RequirementRevision?> GetCurrentAsync(Guid projectId, CancellationToken token) => Task.FromResult(Current);
        public Task<RequirementRevision?> GetAsync(Guid projectId, Guid revisionId, CancellationToken token) => Task.FromResult(Current);
        public Task<RequirementSaveResult> TrySaveAtomicallyAsync(Guid? expected, RequirementRevision proposed, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private sealed class FakeJobs : IGenerationJobStore
    {
        private readonly List<GenerationJob> jobs = [];
        private readonly Dictionary<Guid, IReadOnlyList<GenerationCandidate>> candidates = [];
        public GenerationJob? Started { get; private set; }
        public GenerationJob? Completed { get; private set; }

        public Task<GenerationJob?> FindByKeyAsync(Guid projectId, Guid actorId, string key, CancellationToken token) =>
            Task.FromResult(jobs.SingleOrDefault(j => j.ProjectId == projectId && j.RequestedBy == actorId && j.IdempotencyKey == key));
        public Task<GenerationJob?> GetAsync(Guid projectId, Guid jobId, CancellationToken token) =>
            Task.FromResult(jobs.SingleOrDefault(j => j.ProjectId == projectId && j.Id == jobId));
        public Task<IReadOnlyList<GenerationCandidate>> GetCandidatesAsync(Guid projectId, Guid jobId, CancellationToken token) =>
            Task.FromResult(candidates.GetValueOrDefault(jobId) ?? []);
        public Task<ProtectedWriteStatus> TryStartAsync(GenerationJob running, long version, CancellationToken token)
        {
            Assert.Equal(3, version);
            Started = running;
            jobs.Add(running);
            return Task.FromResult(ProtectedWriteStatus.Written);
        }
        public Task<ProtectedWriteStatus> TryCompleteAsync(GenerationJob completed, IReadOnlyList<GenerationCandidate> items, long version, CancellationToken token)
        {
            Completed = completed;
            jobs.RemoveAll(j => j.Id == completed.Id);
            jobs.Add(completed);
            candidates[completed.Id] = items;
            return Task.FromResult(ProtectedWriteStatus.Written);
        }
    }

    private sealed class FakePlans : IPlanCreationStore
    {
        public PlanRevisionSnapshot? Created { get; private set; }
        public int Writes { get; private set; }
        public Task<ProtectedWriteStatus> TryCreateAsync(PlanRevisionSnapshot first, IssuedValidationEvidence evidence, long version, CancellationToken token)
        {
            Created = first;
            Writes++;
            return Task.FromResult(ProtectedWriteStatus.Written);
        }
    }

    private sealed class FakeCompute : IPlanningComputeClient
    {
        public int Runs { get; private set; }
        public string Outcome { get; set; } = GenerationOutcomes.Success;
        public Exception? Failure { get; set; }
        public bool PlanValid { get; set; } = true;
        public LandFrameInput? LastLandFrameInput { get; private set; }
        /// <summary>Buildable footprint reported by the fake feasibility engine; a program needing more is INFEASIBLE.</summary>
        public double BuildableArea { get; set; } = 96;
        public EnvelopeLimits? Limits { get; set; }
        public GenerationInputDto? LastFeasibilityInput { get; private set; }

        public Task<EnvelopeLimits?> EnvelopeLimitsAsync(GenerationInputDto input, V3GenerationContext context, CancellationToken token) =>
            Task.FromResult(Limits);

        public Task<LandFrameResult> BuildLandFrameAsync(LandFrameInput input, CancellationToken cancellationToken)
        {
            LastLandFrameInput = input;
            var pts = input.Exterior;
            var open = pts.Count > 1 && pts[0].X == pts[^1].X && pts[0].Y == pts[^1].Y ? pts.Take(pts.Count - 1).ToArray() : pts.ToArray();
            var digest = LandFrameDigest.Compute("LOCAL", 0, 0, open.Select(p => (p.X, p.Y)).ToArray());
            return Task.FromResult(new LandFrameResult(true, "VALID", open, """{"frameId":"00000000-0000-0000-0000-000000000000","crs":"LOCAL"}""",
                digest, [], "LOCAL", [0, 0]));
        }

        public Task<LandCheckResult> ValidateLandAsync(Guid projectId, Guid landRevisionId, MetricLandDto land, CancellationToken token) =>
            Task.FromResult(new LandCheckResult(true, "LAND_VALID", 120, 4));

        public Task<FeasibilityResultDto> AssessFeasibilityAsync(GenerationInputDto input, bool synthetic, CancellationToken token)
        {
            LastFeasibilityInput = input;
            var requiredArea = input.RoomProgram.Rooms.Sum(r => r.Dimensions.MinWidthM * r.Dimensions.MinDepthM);
            return Task.FromResult(new FeasibilityResultDto
            {
                SchemaVersion = FeasibilitySchemas.Result,
                ProjectId = input.ProjectId,
                LandRevisionId = input.LandRevisionId,
                RequirementsRevisionId = input.RequirementsRevisionId,
                Status = requiredArea <= BuildableArea ? FeasibilityStatuses.Feasible : FeasibilityStatuses.Infeasible,
                BuildableFootprint = input.Land,
                LandAreaM2 = 120,
                BuildableAreaM2 = BuildableArea,
                RequiredAreaM2 = requiredArea,
                RegulatoryEvidenceStatus = input.RegulatoryEvidence.Status,
                RuleSetVersion = input.RegulatoryEvidence.RuleSetVersion,
                FeasibilityPolicyVersion = "d02-finite-edge-synthetic-v1",
                Diagnostics = [new DiagnosticDto { Code = "PRELIMINARY_AREA_ONLY", Severity = "WARNING", Message = "Synthetic setbacks allow enough total area." }],
            });
        }

        public Func<GenerationInputDto, bool>? Fits { get; set; }
        public string Reason { get; set; } = "REGULATORY_EVIDENCE_MISSING";

        public Task<GenerationResultDto> RunGenerationV3Async(GenerationInputDto input, SiteContextV3Dto site,
            RegulationContextV3Dto regulation, DesignInputsV3Dto design, System.Text.Json.JsonElement? requirements,
            CancellationToken token)
        {
            Outcome = Fits is null || Fits(input) ? GenerationOutcomes.Success : GenerationOutcomes.Infeasible;
            Reason = "GENERATION_FAILED";
            return RunGenerationAsync(input, true, token);
        }

        public Task<GenerationResultDto> RunGenerationAsync(GenerationInputDto input, bool synthetic, CancellationToken token)
        {
            Runs++;
            if (Failure is not null) throw Failure;
            Assert.True(synthetic);
            var success = Outcome == GenerationOutcomes.Success;
            return Task.FromResult(new GenerationResultDto
            {
                SchemaVersion = GenerationSchemas.Result, ProjectId = input.ProjectId, LandRevisionId = input.LandRevisionId,
                RequirementsRevisionId = input.RequirementsRevisionId, Outcome = Outcome, Seed = input.Seed,
                ReasonCode = success ? null : Reason, AlgorithmVersion = "test",
                Diagnostics = success ? [] : [new DiagnosticDto { Code = "REGULATORY_EVIDENCE_MISSING", Severity = "CRITICAL", Message = "Missing." }],
                Alternatives = success ? Enumerable.Range(0, 3).Select(i => Alternative(input, i)).ToArray() : [],
            });
        }

        /// <summary>A finding the envelope check reports for any plan it is given.</summary>
        public string? EnvelopeFinding { get; set; }
        public PlanCheckRequest? LastPlanCheck { get; private set; }

        public Task<PlanCheckResult> ValidatePlanAsync(PlanCheckRequest request, CancellationToken token) =>
            Task.FromResult((LastPlanCheck = request) is var _ && EnvelopeFinding is { } finding
                ? new PlanCheckResult(false, true, "captain-plan-validation/1",
                    [new DiagnosticDto { Code = finding, Severity = "CRITICAL", Message = finding }])
                : PlanValid
                ? new PlanCheckResult(true, true, "captain-plan-validation/1", [])
                : new PlanCheckResult(false, true, "captain-plan-validation/1",
                    [new DiagnosticDto { Code = "ROOMS_OVERLAP", Severity = "CRITICAL", Message = "Two rooms overlap." }]));

        private static GenerationAlternativeDto Alternative(GenerationInputDto input, int index)
        {
            var plan = Guid.NewGuid();
            return new GenerationAlternativeDto
            {
                ProjectId = input.ProjectId, LandRevisionId = input.LandRevisionId, RequirementsRevisionId = input.RequirementsRevisionId,
                AlternativeId = Guid.NewGuid(), AlgorithmVersion = "test",
                Geometry = new PlanGeometryDto
                {
                    SchemaVersion = GeometrySchemaInfo.DraftVersion, ProjectId = input.ProjectId, PlanId = plan,
                    LandRevisionId = input.LandRevisionId, RequirementsRevisionId = input.RequirementsRevisionId,
                    CoordinateSystem = input.Land.CoordinateSystem, Floors = [new FloorDto { Id = Guid.NewGuid(), Level = 0, Rooms = [], Walls = [], Openings = [] }],
                },
                Metrics = new AlternativeMetricsDto { FloorAreaM2 = 30, FootprintAreaM2 = 30, RoomCount = 3 },
                Validation = new ValidationResultDto
                {
                    ProjectId = input.ProjectId, LandRevisionId = input.LandRevisionId, RequirementsRevisionId = input.RequirementsRevisionId,
                    ValidationId = Guid.NewGuid(), CandidateId = plan, GeometryHash = new string('b', 64), GeometryValid = true,
                    RequirementsMatch = true, RegulatoryEvidenceStatus = "REVIEWED", HasBlockingIssues = false, ValidatorVersion = "test",
                    RuleSetVersion = "synthetic", ValidatedAtUtc = DateTimeOffset.UtcNow, Diagnostics = [],
                },
                DiversitySignature = new DiversitySignatureDto { Version = "v", Value = $"s{index}" },
            };
        }
    }

    // ---------------------------------------------------------------- Survey Plan Intelligence: pin and field review

    private const string Evidence = """
        {"fields":[
          {"key":"lot_number","value":"7","classification":"RELIABLE","unit":null,"number":null},
          {"key":"area_m2","value":"455.20","classification":"RELIABLE","unit":"m2","number":455.2},
          {"key":"area_lachchams","value":"01","classification":"CONFLICTING","unit":"lachcham (VC)","number":1}
        ],"measurements":[]}
        """;

    private sealed class FakePins : IProjectLocationPinStore
    {
        public ProjectLocationPin? Pin { get; set; }
        public Task<ProjectLocationPin?> GetAsync(Guid projectId, CancellationToken token) => Task.FromResult(Pin);
        public Task<ProtectedWriteStatus> SaveAsync(ProjectLocationPin pin, long authorizationVersion, CancellationToken token)
        {
            if (pin.Version != (Pin?.Version ?? 0) + 1) return Task.FromResult(ProtectedWriteStatus.Conflict);
            Pin = pin;
            return Task.FromResult(ProtectedWriteStatus.Written);
        }
    }

    private sealed class FakeExtractions(Guid surveyId, Guid extractionId, string json = Evidence) : ISurveyExtractionReader
    {
        public Task<SurveyExtractionView?> GetAsync(Guid projectId, Guid id, CancellationToken token) => Task.FromResult(
            projectId == Project && id == surveyId
                ? new SurveyExtractionView(extractionId, surveyId, "NEEDS_REVIEW", "PDF_TEXT", json, DateTimeOffset.UtcNow) : null);
    }

    private sealed class FakeFieldReviews : ISurveyFieldReviewStore
    {
        public List<SurveyFieldReview> Items { get; } = [];
        public Task<IReadOnlyList<SurveyFieldReview>> ListAsync(Guid projectId, Guid surveyId, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<SurveyFieldReview>>(Items.Where(r => r.SurveyId == surveyId).OrderByDescending(r => r.Version).ToArray());
        public Task<ProtectedWriteStatus> AppendAsync(SurveyFieldReview review, Guid projectId, long authorizationVersion, CancellationToken token)
        {
            if (review.Version != Items.Count + 1) return Task.FromResult(ProtectedWriteStatus.Conflict);
            Items.Add(review);
            return Task.FromResult(ProtectedWriteStatus.Written);
        }
    }

    private static PlanningAccess Owner(bool authorized = true) => new(new User(), new Authorization(authorized));

    private const string PlaceEvidence = """
        {"fields":[{"key":"district","value":"Jaffna","classification":"RELIABLE"},
                   {"key":"village","value":"Sample Village","classification":"RELIABLE"},
                   {"key":"lot_number","value":"3","classification":"RELIABLE"}]}
        """;

    private sealed class FakeComparison : ILocationComparisonClient
    {
        public string Outcome { get; set; } = "POSSIBLE_MATCH";
        public bool Down { get; set; }
        public SelectedProjectLocation? Selected { get; private set; }
        public IReadOnlyDictionary<string, string>? Survey { get; private set; }

        public Task<LocationComparison> CompareAsync(SelectedProjectLocation? selected, IReadOnlyDictionary<string, string> survey, CancellationToken token)
        {
            if (Down) throw new DependencyFailureException("python", DependencyFailureKind.Unavailable);
            (Selected, Survey) = (selected, survey);
            return Task.FromResult(new LocationComparison(Outcome, "NOT_VERIFIED", ["synthetic reason"], [], null,
                Outcome is "POSSIBLE_MISMATCH" or "CLEAR_MISMATCH", []));
        }
    }

    private static (SurveyFieldReviewService Reviews, SurveyLocationService Location, FakeFieldReviews Store, Guid Survey, Guid Extraction) Located(
        FakeComparison comparison, FakePins pins, bool owner = true)
    {
        var (survey, extraction) = (Guid.NewGuid(), Guid.NewGuid());
        var reader = new FakeExtractions(survey, extraction, PlaceEvidence);
        var store = new FakeFieldReviews();
        var location = new SurveyLocationService(Owner(owner), reader, store, pins, new FakeLands(), comparison);
        return (new SurveyFieldReviewService(Owner(owner), reader, store, TimeProvider.System, location), location, store, survey, extraction);
    }

    [Fact]
    public async Task Location_check_compares_the_saved_pin_with_the_reviewed_survey_values()
    {
        var comparison = new FakeComparison();
        var pins = new FakePins { Pin = new ProjectLocationPin(Project, 9.6, 80.0, "Sample Village", 1, Actor, DateTimeOffset.UtcNow) };
        var (reviews, location, _, survey, extraction) = Located(comparison, pins);
        await reviews.ReviewAsync(Project, survey, extraction, 0,
            [new SurveyFieldDecision("village", 1, "CORRECT", "Corrected Village"), new SurveyFieldDecision("lot_number", 2, "REJECT", null)],
            null, null, default);

        var result = await location.GetAsync(Project, survey, default);

        Assert.Equal(("POSSIBLE_MATCH", "PIN"), (result.Value!.Comparison.Outcome, result.Value.Selected!.Origin));
        Assert.Equal((9.6, 80.0, "Sample Village"), (comparison.Selected!.Latitude!.Value, comparison.Selected.Longitude!.Value, comparison.Selected.LocalityName));
        Assert.Equal("Corrected Village", comparison.Survey!["village"]);
        Assert.Equal("Jaffna", comparison.Survey["district"]);
        Assert.False(comparison.Survey.ContainsKey("lot_number")); // only places are compared
        Assert.Equal(9.6, pins.Pin!.Latitude); // the pin is never moved
        Assert.Equal(PlanningStatus.NotFound, (await Located(comparison, pins, owner: false).Location.GetAsync(Project, survey, default)).Status);
    }

    [Theory]
    [InlineData("POSSIBLE_MISMATCH")]
    [InlineData("CLEAR_MISMATCH")]
    public async Task Confirming_across_a_location_mismatch_needs_a_recorded_explanation(string outcome)
    {
        var (reviews, _, store, survey, extraction) = Located(new FakeComparison { Outcome = outcome }, new FakePins());
        SurveyFieldDecision[] confirm = [new("district", 0, "CONFIRM", null)];

        var refused = await reviews.ReviewAsync(Project, survey, extraction, 0, confirm, null, null, default);
        Assert.Equal((PlanningStatus.ValidationFailed, "LOCATION_MISMATCH_UNACKNOWLEDGED"), (refused.Status, refused.Code));
        Assert.Empty(store.Items);

        var explained = await reviews.ReviewAsync(Project, survey, extraction, 0, confirm,
            new LocationAcknowledgement(outcome, "The plan covers my land under its older address."), null, default);
        Assert.Equal(PlanningStatus.Success, explained.Status);
        var later = await reviews.ReviewAsync(Project, survey, extraction, 1, [new("village", 1, "CONFIRM", null)], null, null, default);
        Assert.Equal(PlanningStatus.Success, later.Status); // the recorded explanation still applies to the same outcome
    }

    [Fact]
    public async Task Rejecting_values_or_an_unreachable_comparison_does_not_block_a_review()
    {
        var comparison = new FakeComparison { Outcome = "CLEAR_MISMATCH" };
        var (reviews, location, _, survey, extraction) = Located(comparison, new FakePins());
        Assert.Equal(PlanningStatus.Success,
            (await reviews.ReviewAsync(Project, survey, extraction, 0, [new("district", 0, "REJECT", null)], null, null, default)).Status);

        comparison.Down = true;
        Assert.Equal("VALIDATION_UNAVAILABLE", (await location.GetAsync(Project, survey, default)).Value!.Comparison.Outcome);
        Assert.Equal(PlanningStatus.Success,
            (await reviews.ReviewAsync(Project, survey, extraction, 1, [new("village", 1, "CONFIRM", null)], null, null, default)).Status);
    }

    // ---------------------------------------------------------------- Survey boundary drafts

    private sealed class FakeDrafts : ISurveyBoundaryDraftStore
    {
        public SurveyBoundaryDraft? Row { get; set; }
        public Task<SurveyBoundaryDraft?> GetAsync(Guid projectId, Guid surveyId, CancellationToken token) =>
            Task.FromResult(Row is { } r && r.ProjectId == projectId && r.SurveyId == surveyId ? Row : null);
        public Task<ProtectedWriteStatus> SaveAsync(SurveyBoundaryDraft draft, long authorizationVersion, CancellationToken token)
        {
            if (draft.Version != (Row?.Version ?? 0) + 1) return Task.FromResult(ProtectedWriteStatus.Conflict);
            Row = draft;
            return Task.FromResult(ProtectedWriteStatus.Written);
        }
    }

    private const string Draft = """{"schema":1,"page":1,"closed":false,"points":[{"x":10.5,"y":20},{"x":80,"y":22.25}],"note":"corner A"}""";

    private static SurveyBoundaryDraftService Drafts(FakeDrafts store, Guid survey, Guid extraction, bool owner = true) =>
        new(Owner(owner), new FakeExtractions(survey, extraction), store, TimeProvider.System);

    [Fact]
    public async Task Boundary_draft_is_saved_resumed_updated_and_discarded_with_versions()
    {
        var (survey, extraction, store) = (Guid.NewGuid(), Guid.NewGuid(), new FakeDrafts());
        var service = Drafts(store, survey, extraction);

        var none = (await service.GetAsync(Project, survey, default)).Value!;
        Assert.Equal((null, 0), (none.Draft, none.Version));

        var saved = await service.SaveAsync(Project, survey, extraction, 0, Draft, default);
        Assert.Equal(PlanningStatus.Success, saved.Status);
        Assert.Equal((1, "ACTIVE"), (saved.Value!.Version, saved.Value.Draft!.Status));
        Assert.Equal(Draft, (await service.GetAsync(Project, survey, default)).Value!.Draft!.DraftJson);

        var updated = await service.SaveAsync(Project, survey, extraction, 1, Draft.Replace("corner A", "corner B"), default);
        Assert.Equal(2, updated.Value!.Version);

        var discarded = await service.DiscardAsync(Project, survey, 2, default);
        Assert.Equal((PlanningStatus.Success, null, 3), (discarded.Status, discarded.Value!.Draft, discarded.Value.Version));
        Assert.Null((await service.GetAsync(Project, survey, default)).Value!.Draft);
        Assert.Equal("DISCARDED", store.Row!.Status); // kept, never deleted

        var again = await service.SaveAsync(Project, survey, extraction, 3, Draft, default);
        Assert.Equal(4, again.Value!.Version);
    }

    [Fact]
    public async Task Boundary_draft_refuses_stale_versions_and_a_different_extraction()
    {
        var (survey, extraction, store) = (Guid.NewGuid(), Guid.NewGuid(), new FakeDrafts());
        var service = Drafts(store, survey, extraction);
        Assert.Equal(PlanningStatus.Success, (await service.SaveAsync(Project, survey, extraction, 0, Draft, default)).Status);

        var stale = await service.SaveAsync(Project, survey, extraction, 0, Draft.Replace("corner A", "other"), default);
        Assert.Equal((PlanningStatus.Conflict, "STALE_DRAFT"), (stale.Status, stale.Code));
        var staleDiscard = await service.DiscardAsync(Project, survey, 0, default);
        Assert.Equal("STALE_DRAFT", staleDiscard.Code);
        var other = await service.SaveAsync(Project, survey, Guid.NewGuid(), 1, Draft, default);
        Assert.Equal((PlanningStatus.Conflict, "STALE_EXTRACTION"), (other.Status, other.Code));
        Assert.Contains("corner A", store.Row!.DraftJson);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"schema":2,"page":1,"points":[]}""")]
    [InlineData("""{"schema":1,"page":0,"points":[]}""")]
    [InlineData("""{"schema":1,"page":1}""")]
    [InlineData("""{"schema":1,"page":1,"points":[{"x":1}]}""")]
    [InlineData("""{"schema":1,"page":1,"points":[{"x":1e9,"y":2}]}""")]
    [InlineData("""{"schema":1,"page":1,"points":[],"note":"bad\u0007control"}""")]
    public async Task Boundary_draft_rejects_malformed_or_hostile_content(string json)
    {
        var (survey, extraction, store) = (Guid.NewGuid(), Guid.NewGuid(), new FakeDrafts());
        var result = await Drafts(store, survey, extraction).SaveAsync(Project, survey, extraction, 0, json, default);
        Assert.Equal(PlanningStatus.ValidationFailed, result.Status);
        Assert.Null(store.Row);
    }

    [Fact]
    public async Task Boundary_draft_limits_points_and_size()
    {
        var (survey, extraction, store) = (Guid.NewGuid(), Guid.NewGuid(), new FakeDrafts());
        var service = Drafts(store, survey, extraction);
        var tooMany = "{\"schema\":1,\"page\":1,\"points\":[" + string.Join(",", Enumerable.Repeat("{\"x\":1,\"y\":2}", 501)) + "]}";
        Assert.Equal("DRAFT_INVALID", (await service.SaveAsync(Project, survey, extraction, 0, tooMany, default)).Code);
        var huge = "{\"schema\":1,\"page\":1,\"points\":[],\"note\":\"" + new string('a', 70_000) + "\"}";
        Assert.Equal("DRAFT_TOO_LARGE", (await service.SaveAsync(Project, survey, extraction, 0, huge, default)).Code);
        Assert.Null(store.Row);
    }

    [Fact]
    public async Task Boundary_draft_may_be_unfinished_or_self_crossing_because_only_confirmation_validates_geometry()
    {
        var (survey, extraction, store) = (Guid.NewGuid(), Guid.NewGuid(), new FakeDrafts());
        var bowTie = """{"schema":1,"page":1,"closed":true,"points":[{"x":0,"y":0},{"x":100,"y":100},{"x":100,"y":0},{"x":0,"y":100}]}""";
        Assert.Equal(PlanningStatus.Success, (await Drafts(store, survey, extraction).SaveAsync(Project, survey, extraction, 0, bowTie, default)).Status);
    }

    [Fact]
    public async Task Boundary_draft_is_invisible_to_a_non_owner_and_for_an_unknown_survey()
    {
        var (survey, extraction, store) = (Guid.NewGuid(), Guid.NewGuid(), new FakeDrafts());
        var stranger = Drafts(store, survey, extraction, owner: false);
        Assert.Equal(PlanningStatus.NotFound, (await stranger.GetAsync(Project, survey, default)).Status);
        Assert.Equal(PlanningStatus.NotFound, (await stranger.SaveAsync(Project, survey, extraction, 0, Draft, default)).Status);
        Assert.Equal(PlanningStatus.NotFound, (await stranger.DiscardAsync(Project, survey, 0, default)).Status);
        var owner = Drafts(store, survey, extraction);
        Assert.Equal(PlanningStatus.NotFound, (await owner.GetAsync(Project, Guid.NewGuid(), default)).Status);
        Assert.Null(store.Row);
    }

    [Fact]
    public async Task Pin_is_saved_without_any_boundary_and_versioned()
    {
        var pins = new FakePins();
        var service = new ProjectLocationService(Owner(), pins, TimeProvider.System);

        Assert.Null((await service.GetAsync(Project, default)).Value!.Pin);
        var saved = await service.SaveAsync(Project, 0, 9.6615, 80.0255, "  Sample Village ", default);
        Assert.Equal(PlanningStatus.Success, saved.Status);
        Assert.Equal((9.6615, 80.0255, "Sample Village", 1), (saved.Value!.Pin!.Latitude, saved.Value.Pin.Longitude, saved.Value.Pin.LocalityName, saved.Value.Pin.Version));
        var stale = await service.SaveAsync(Project, 0, 9.7, 80.0, "Elsewhere", default);
        Assert.Equal((PlanningStatus.Conflict, "STALE_LOCATION"), (stale.Status, stale.Code));
        Assert.Equal(9.6615, pins.Pin!.Latitude);
    }

    [Theory]
    [InlineData(91, 80, "x")]
    [InlineData(9, 181, "x")]
    [InlineData(double.NaN, 80, "x")]
    [InlineData(9, 80, "  ")]
    public async Task Pin_rejects_invalid_input(double latitude, double longitude, string locality)
    {
        var pins = new FakePins();
        var result = await new ProjectLocationService(Owner(), pins, TimeProvider.System).SaveAsync(Project, 0, latitude, longitude, locality, default);
        Assert.Equal((PlanningStatus.ValidationFailed, "LAND_LOCATION_INVALID"), (result.Status, result.Code));
        Assert.Null(pins.Pin);
    }

    [Fact]
    public async Task Pin_and_field_review_are_invisible_to_a_non_owner()
    {
        var survey = Guid.NewGuid();
        var pins = new FakePins();
        var reviews = new FakeFieldReviews();
        Assert.Equal(PlanningStatus.NotFound, (await new ProjectLocationService(Owner(false), pins, TimeProvider.System).SaveAsync(Project, 0, 9, 80, "x", default)).Status);
        var service = new SurveyFieldReviewService(Owner(false), new FakeExtractions(survey, Guid.NewGuid()), reviews, TimeProvider.System);
        Assert.Equal(PlanningStatus.NotFound, (await service.ListAsync(Project, survey, default)).Status);
        Assert.Null(pins.Pin);
    }

    [Fact]
    public async Task Field_review_keeps_the_extracted_value_beside_the_customers_decision_and_merges_revisions()
    {
        var (survey, extraction) = (Guid.NewGuid(), Guid.NewGuid());
        var reviews = new FakeFieldReviews();
        var service = new SurveyFieldReviewService(Owner(), new FakeExtractions(survey, extraction), reviews, TimeProvider.System);

        var first = await service.ReviewAsync(Project, survey, extraction, 0,
            [new SurveyFieldDecision("lot_number", 0, "CONFIRM", null), new SurveyFieldDecision("village", null, "SUPPLY", "Sample Village")], null, null, default);
        Assert.Equal(PlanningStatus.Success, first.Status);
        var second = await service.ReviewAsync(Project, survey, extraction, 1,
            [new SurveyFieldDecision("area_m2", 1, "CORRECT", "455.25")], null, "checked on site", default);
        Assert.Equal(PlanningStatus.Success, second.Status);

        var fields = second.Value!.Fields.ToDictionary(f => f.Key);
        Assert.Equal(("7", "7", "EXTRACTED_VALUE_CONFIRMED"), (fields["lot_number"].ExtractedValue, fields["lot_number"].Value, fields["lot_number"].Basis));
        Assert.Equal(("455.20", "455.25", "CUSTOMER_CORRECTED"), (fields["area_m2"].ExtractedValue, fields["area_m2"].Value, fields["area_m2"].Basis));
        Assert.Equal(455.25, fields["area_m2"].Number);
        Assert.Equal((null, "CUSTOMER_SUPPLIED"), (fields["village"].ExtractedValue, fields["village"].Basis));
        Assert.Equal(2, second.Value.Version);
        Assert.True(SurveyFieldReviewService.ConfirmsArea([second.Value], 455.25, "M2"));
        Assert.False(SurveyFieldReviewService.ConfirmsArea([second.Value], 455.20, "M2"));
        Assert.False(SurveyFieldReviewService.ConfirmsArea([second.Value], 455.25, "FT2"));

        var stale = await service.ReviewAsync(Project, survey, extraction, 1, [new SurveyFieldDecision("lot_number", 0, "REJECT", null)], null, null, default);
        Assert.Equal((PlanningStatus.Conflict, "STALE_REVIEW_VERSION"), (stale.Status, stale.Code));
        var old = await service.ReviewAsync(Project, survey, Guid.NewGuid(), 2, [new SurveyFieldDecision("lot_number", 0, "REJECT", null)], null, null, default);
        Assert.Equal((PlanningStatus.Conflict, "STALE_EXTRACTION"), (old.Status, old.Code));
    }

    [Theory]
    [InlineData("area_lachchams", 2, "CONFIRM", null, "CONFLICT_NOT_ACKNOWLEDGED")]
    [InlineData("lot_number", 1, "CONFIRM", null, "FIELD_NOT_FOUND")]
    [InlineData("lot_number", 9, "CONFIRM", null, "FIELD_NOT_FOUND")]
    [InlineData("lot_number", 0, "CONFIRM", "8", "CONFIRM_TAKES_NO_VALUE")]
    [InlineData("lot_number", 0, "CORRECT", " ", "VALUE_REQUIRED")]
    [InlineData("area_m2", 1, "CORRECT", "about 400", "VALUE_INVALID")]
    [InlineData("area_m2", 1, "CORRECT", "-4", "VALUE_INVALID")]
    [InlineData("boundary_polygon", null, "SUPPLY", "x", "FIELD_NOT_SUPPLYABLE")]
    [InlineData("lot_number", 0, "APPROVE", null, "ACTION_INVALID")]
    public async Task Field_review_refuses_unsafe_decisions(string key, int? index, string action, string? value, string code)
    {
        var (survey, extraction) = (Guid.NewGuid(), Guid.NewGuid());
        var reviews = new FakeFieldReviews();
        var service = new SurveyFieldReviewService(Owner(), new FakeExtractions(survey, extraction), reviews, TimeProvider.System);
        var result = await service.ReviewAsync(Project, survey, extraction, 0, [new SurveyFieldDecision(key, index, action, value)], null, null, default);
        Assert.Equal((PlanningStatus.ValidationFailed, code), (result.Status, result.Code));
        Assert.Empty(reviews.Items);
    }

    [Fact]
    public async Task A_conflicting_value_can_be_confirmed_only_with_explicit_acknowledgement()
    {
        var (survey, extraction) = (Guid.NewGuid(), Guid.NewGuid());
        var service = new SurveyFieldReviewService(Owner(), new FakeExtractions(survey, extraction), new FakeFieldReviews(), TimeProvider.System);
        var result = await service.ReviewAsync(Project, survey, extraction, 0,
            [new SurveyFieldDecision("area_lachchams", 2, "CONFIRM", null, AcknowledgeConflict: true)], null, null, default);
        Assert.Equal(PlanningStatus.Success, result.Status);
        Assert.Equal("CONFLICTING", result.Value!.Fields.Single().Classification);
    }

    [Fact]
    public async Task Area_confirmed_field_by_field_is_accepted_as_review_evidence_for_the_land()
    {
        var (survey, extraction) = (Guid.NewGuid(), Guid.NewGuid());
        var surveys = new FakeSurveys();
        surveys.AddOwned(Project, survey, Actor);
        var fieldReviews = new FakeFieldReviews();
        var land = new LandService(Owner(), new FakeLands(), new FakeCompute(), surveys, TimeProvider.System, fieldReviews: fieldReviews);
        CoordinatePointDto[] exterior = [new() { X = 0, Y = 0 }, new() { X = 12, Y = 0 }, new() { X = 12, Y = 10 }, new() { X = 0, Y = 10 }];
        var command = new SubmitLandCommand(exterior, null, survey,
            ReportedArea: new ReportedLandAreaInput(455.2, "M2", survey, 1, "table", "ManuallyReviewed"));

        Assert.Equal("REPORTED_AREA_REVIEW_EVIDENCE_REQUIRED", (await land.SubmitAsync(Project, command, default)).Code);
        await new SurveyFieldReviewService(Owner(), new FakeExtractions(survey, extraction), fieldReviews, TimeProvider.System)
            .ReviewAsync(Project, survey, extraction, 0, [new SurveyFieldDecision("area_m2", 1, "CONFIRM", null)], null, null, default);
        var saved = await land.SubmitAsync(Project, command, default);
        Assert.Equal(PlanningStatus.Success, saved.Status);
        Assert.Equal(455.2, saved.Value!.ReportedArea!.OriginalValue);
        Assert.Equal(120d, saved.Value.AreaM2); // the reported area never replaces the calculated one
    }
}
