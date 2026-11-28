using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Generation.Services;

namespace BuildMind.Infrastructure.Tests.Integration;

/// <summary>
/// Isolated D05 orchestration tests. These fakes are NOT authoritative providers;
/// no production authorization, persistence, evidence or database is exercised.
/// </summary>
public sealed class M6GenerationJobOrchestratorTests
{
    private static readonly Guid ProjectId = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid LandId = Guid.Parse("10000000-0000-4000-8000-000000000002");
    private static readonly Guid RequirementsId = Guid.Parse("10000000-0000-4000-8000-000000000003");
    private static readonly Guid ActorId = Guid.Parse("10000000-0000-4000-8000-000000000005");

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
        "status":"MISSING","ruleSetVersion":null,"constraints":[],
        "gaps":[{"code":"SETBACK_EVIDENCE_MISSING"}]
      },
      "seed":42
    }
    """;

    private const string NeedsReviewJson = """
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
      "diagnostics":[{"code":"SETBACK_EVIDENCE_MISSING","severity":"CRITICAL",
        "message":"Setback evidence is missing.","path":null,
        "relatedEntityIds":[],"sourceReferenceIds":[]}]
    }
    """;

    private static GenerationInputDto ValidInput() => GenerationContractBoundary.Parse<GenerationInputDto>(InputJson);
    private static GenerationResultDto NeedsReview() => GenerationContractBoundary.Parse<GenerationResultDto>(NeedsReviewJson);
    private static StartGenerationJobRequest Request(string key = "test-key") =>
        new(ProjectId, key, 42, LandId, RequirementsId);

    private static T SyntheticFixture<T>(string resourceName) where T : class
    {
        using var stream = typeof(M6GenerationJobOrchestratorTests).Assembly
            .GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("Missing synthetic D05 fixture: " + resourceName);
        using var reader = new StreamReader(stream);
        return GenerationContractBoundary.Parse<T>(reader.ReadToEnd());
    }

    private static GenerationInputDto ReviewedInput() =>
        SyntheticFixture<GenerationInputDto>("BuildMind.M6.D05.ReviewedInput");

    private static GenerationResultDto SuccessfulResult() =>
        SyntheticFixture<GenerationResultDto>("BuildMind.M6.D05.SuccessResult");

    private static Scenario SuccessfulScenario()
    {
        var scenario = new Scenario();
        scenario.Context.ResolvedInput = ReviewedInput();
        scenario.Engine.Execute = (_, _) => Task.FromResult(SuccessfulResult());
        return scenario;
    }

    [Fact]
    public async Task Success_requires_all_three_independently_verified_alternatives()
    {
        var scenario = SuccessfulScenario();
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.Accepted, result.Status);
        Assert.Equal(GenerationJobStates.Succeeded, result.Job!.State);
        Assert.Equal(3, result.Job.Result!.Alternatives.Count);
        Assert.Equal(3, scenario.Evidence.Calls);
        Assert.All(scenario.Evidence.Scopes, scope =>
        {
            Assert.Equal(ProjectId, scope.ProjectId);
            Assert.Equal(ActorId, scope.ActorId);
            Assert.Equal(1, scope.AuthorizationVersion);
        });
        Assert.Equal(new[] { "QUEUED", "RUNNING", "SUCCEEDED" }, scenario.Repository.States);
    }

    [Fact]
    public async Task Rejected_first_evidence_never_persists_succeeded_result()
    {
        var scenario = SuccessfulScenario();
        scenario.Evidence.RejectAtCall = 1;
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.Accepted, result.Status);
        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Equal(RegisteredJobDiagnosticCodes.ValidationUnavailable, result.Job.Failure!.ReasonCode);
        Assert.Null(result.Job.Result);
        Assert.Equal(1, scenario.Evidence.Calls);
        Assert.Equal(new[] { "QUEUED", "RUNNING", "FAILED" }, scenario.Repository.States);
    }

    [Fact]
    public async Task Rejected_later_evidence_does_not_persist_partial_alternatives()
    {
        var scenario = SuccessfulScenario();
        scenario.Evidence.RejectAtCall = 3;
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Null(result.Job.Result);
        Assert.Equal(3, scenario.Evidence.Calls);
        Assert.Equal(new[] { "QUEUED", "RUNNING", "FAILED" }, scenario.Repository.States);
    }

    [Fact]
    public async Task Evidence_dependency_exception_fails_safely_without_exposing_secrets()
    {
        var scenario = SuccessfulScenario();
        scenario.Evidence.Error = new InvalidOperationException("private-m7-review-secret");
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Equal(RegisteredJobDiagnosticCodes.GenerationFailed, result.Job.Failure!.ReasonCode);
        Assert.DoesNotContain("private-m7-review-secret", result.Job.Failure.Diagnostics[0].Message);
        Assert.Null(result.Job.Result);
    }

    [Fact]
    public async Task Non_success_engine_outcomes_never_call_authoritative_evidence_verifier()
    {
        var scenario = new Scenario();
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Equal(0, scenario.Evidence.Calls);
    }

    [Fact]
    public async Task Stale_revisions_prevent_evidence_checks_and_success()
    {
        var scenario = SuccessfulScenario();
        scenario.Context.RevisionsCurrent = false;
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Equal(RegisteredJobDiagnosticCodes.InputRevisionMismatch, result.Job.Failure!.ReasonCode);
        Assert.Equal(0, scenario.Evidence.Calls);
    }

    [Fact]
    public async Task M4_repository_writes_carry_the_exact_authenticated_actor_and_authorization_version()
    {
        var scenario = new Scenario();
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.Accepted, result.Status);
        Assert.Equal(3, scenario.Repository.WriteScopes.Count);
        Assert.All(scenario.Repository.WriteScopes, scope =>
        {
            Assert.Equal(ProjectId, scope.ProjectId);
            Assert.Equal(ActorId, scope.ActorId);
            Assert.Equal(1, scope.AuthorizationVersion);
        });
    }

    [Fact]
    public async Task M4_repository_job_read_carries_the_trusted_actor_and_authorization_version()
    {
        var scenario = new Scenario();
        var created = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);
        Assert.Equal(GenerationOperationStatus.Accepted, created.Status);

        var read = await scenario.Orchestrator.GetJobAsync(ProjectId, created.Job!.JobId, CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.Success, read.Status);
        Assert.Single(scenario.Repository.ReadScopes);
        Assert.Equal(ProjectId, scenario.Repository.ReadScopes[0].ProjectId);
        Assert.Equal(ActorId, scenario.Repository.ReadScopes[0].ActorId);
        Assert.Equal(1, scenario.Repository.ReadScopes[0].AuthorizationVersion);
    }

    [Fact]
    public async Task Revoked_owner_cannot_read_job_and_repository_is_not_called()
    {
        var scenario = new Scenario();
        var created = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);
        Assert.Equal(GenerationOperationStatus.Accepted, created.Status);
        scenario.Authorization.Allow = false;

        var read = await scenario.Orchestrator.GetJobAsync(ProjectId, created.Job!.JobId, CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.NotFound, read.Status);
        Assert.Empty(scenario.Repository.ReadScopes);
    }

    private sealed class Scenario
    {
        public FakeUser User { get; } = new();
        public FakeAuthorization Authorization { get; } = new();
        public FakeInputContext Context { get; } = new();
        public FakeRepository Repository { get; } = new();
        public FakeEngine Engine { get; } = new();
        public FakeEvidenceVerifier Evidence { get; } = new();

        public GenerationJobOrchestrator Orchestrator =>
            new(User, Authorization, Context, Engine, Repository, Evidence, TimeProvider.System);
    }

    [Fact]
    public async Task Unexpected_engine_exception_becomes_durable_safe_failed_transition()
    {
        var scenario = new Scenario();
        scenario.Engine.Execute = (_, _) => throw new InvalidOperationException("private-secret-host-and-payload");

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.Accepted, result.Status);
        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Equal(RegisteredJobDiagnosticCodes.GenerationFailed, result.Job.Failure!.ReasonCode);
        Assert.DoesNotContain("private-secret", result.Job.Failure.Diagnostics[0].Message);
        Assert.Equal(new[] { "QUEUED", "RUNNING", "FAILED" }, scenario.Repository.States);
        Assert.Equal(1, scenario.Engine.Calls);
    }

    [Fact]
    public async Task Typed_engine_timeout_persists_failed_job_with_registered_reason()
    {
        var scenario = new Scenario();
        scenario.Engine.Execute = (_, _) => throw new DependencyFailureException("python", DependencyFailureKind.Timeout);

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Equal(RegisteredJobDiagnosticCodes.GenerationTimeout, result.Job.Failure!.ReasonCode);
        Assert.Equal(new[] { "QUEUED", "RUNNING", "FAILED" }, scenario.Repository.States);
    }

    [Fact]
    public async Task Unreviewed_engine_result_never_becomes_authoritative_success()
    {
        var scenario = new Scenario();
        scenario.Engine.Execute = (_, _) => Task.FromResult<GenerationResultDto>(NeedsReview());

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationJobStates.Failed, result.Job!.State);
        Assert.Equal(RegisteredJobDiagnosticCodes.SetbackEvidenceMissing, result.Job.Failure!.ReasonCode);
        Assert.Null(result.Job.Result);
    }

    [Fact]
    public async Task Unauthorized_actor_is_rejected_before_input_and_engine_execution()
    {
        var scenario = new Scenario();
        scenario.Authorization.Allow = false;

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.NotFound, result.Status);
        Assert.Equal(0, scenario.Context.ResolveCalls);
        Assert.Equal(0, scenario.Engine.Calls);
        Assert.Empty(scenario.Repository.States);
    }

    [Fact]
    public async Task Invalid_idempotency_key_is_rejected_before_authorization()
    {
        var scenario = new Scenario();
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request("invalid key!"), CancellationToken.None);
        Assert.Equal(GenerationOperationStatus.InvalidRequest, result.Status);
        Assert.Equal(0, scenario.Authorization.Calls);
        Assert.Equal(0, scenario.Engine.Calls);
    }

    [Fact]
    public async Task Stale_revision_is_rejected_without_creating_a_job()
    {
        var scenario = new Scenario();
        var bad = Request() with { ExpectedLandRevisionId = Guid.NewGuid() };

        var result = await scenario.Orchestrator.StartOrReplayAsync(bad, CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.RevisionConflict, result.Status);
        Assert.Empty(scenario.Repository.States);
        Assert.Equal(0, scenario.Engine.Calls);
    }

    [Fact]
    public async Task Repository_replay_does_not_invoke_engine_or_start_new_run()
    {
        var scenario = new Scenario();
        scenario.Repository.ReplayCreated = true;
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.Replayed, result.Status);
        Assert.Equal(GenerationJobStates.Queued, result.Job!.State);
        Assert.Equal(0, scenario.Engine.Calls);
        Assert.Equal(new[] { "QUEUED" }, scenario.Repository.States);
    }

    [Fact]
    public async Task Caller_cancellation_propagates_after_safe_failed_transition_attempt()
    {
        var scenario = new Scenario();
        using var cts = new CancellationTokenSource();
        scenario.Engine.Execute = (_, _) => { cts.Cancel(); throw new OperationCanceledException(cts.Token); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scenario.Orchestrator.StartOrReplayAsync(Request(), cts.Token));

        Assert.Equal(new[] { "QUEUED", "RUNNING", "FAILED" }, scenario.Repository.States);
    }

    [Fact]
    public async Task Repository_replay_from_wrong_fingerprint_is_never_published()
    {
        var scenario = new Scenario();
        scenario.Repository.CreateOverride = queued =>
            new GenerationJobCreateResult(GenerationJobCreateStatus.Replayed,
                MutateIdentity(queued, fingerprint: new string('b', 64)));

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.DependencyUnavailable, result.Status);
        Assert.Null(result.Job);
        Assert.Equal(0, scenario.Engine.Calls);
    }

    [Fact]
    public async Task Repository_created_wrong_project_is_never_executed()
    {
        var scenario = new Scenario();
        scenario.Repository.CreateOverride = queued =>
            new GenerationJobCreateResult(GenerationJobCreateStatus.Created,
                MutateIdentity(queued, projectId: Guid.NewGuid()));

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.DependencyUnavailable, result.Status);
        Assert.Null(result.Job);
        Assert.Equal(0, scenario.Engine.Calls);
    }

    [Fact]
    public async Task Repository_running_transition_wrong_job_is_never_executed()
    {
        var scenario = new Scenario();
        scenario.Repository.TransitionOverride = (previous, proposed) =>
            new GenerationJobTransitionResult(GenerationJobTransitionStatus.Transitioned,
                MutateIdentity(proposed, jobId: Guid.NewGuid()));

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.DependencyUnavailable, result.Status);
        Assert.Null(result.Job);
        Assert.Equal(0, scenario.Engine.Calls);
    }

    [Fact]
    public async Task Repository_lookup_wrong_project_is_never_published()
    {
        var scenario = new Scenario();
        scenario.Repository.LookupOverride = (project, jobId) =>
            MutateIdentity(new GenerationJobDto
            {
                SchemaVersion = GenerationJobWire.SchemaVersion,
                ProjectId = project,
                LandRevisionId = LandId,
                RequirementsRevisionId = RequirementsId,
                JobId = jobId,
                CorrelationId = Guid.NewGuid(),
                Seed = 42,
                State = GenerationJobStates.Queued,
                Idempotency = new JobIdempotencyDto
                {
                    Key = "lookup", ProjectId = project, Operation = GenerationJobWire.Operation,
                    InputFingerprint = new string('a', 64), Seed = 42,
                },
                InputFingerprint = new string('a', 64),
                CreatedAtUtc = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero),
            }, projectId: Guid.NewGuid());

        var result = await scenario.Orchestrator.GetJobAsync(ProjectId, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.NotFound, result.Status);
        Assert.Null(result.Job);
    }

    [Fact]
    public async Task Terminal_conflict_read_back_queued_is_not_reported_as_accepted()
    {
        var scenario = new Scenario();
        ForceTerminalConflict(scenario, persistRunning: false);
        // Deliberately leave the fake repository QUEUED while reporting RUNNING;
        // the production orchestrator must reject the resulting stale read-back.
        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.RevisionConflict, result.Status);
        Assert.Null(result.Job);
        Assert.Equal(1, scenario.Engine.Calls);
    }

    [Fact]
    public async Task Terminal_conflict_read_back_running_is_not_reported_as_accepted()
    {
        var scenario = new Scenario();
        GenerationJobDto? running = null;
        ForceTerminalConflict(scenario, onRunning: value => running = value);
        scenario.Repository.LookupOverride = (_, _) => running;

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.NotNull(running);
        Assert.Equal(GenerationJobStates.Running, running!.State);
        Assert.Equal(GenerationOperationStatus.RevisionConflict, result.Status);
        Assert.Null(result.Job);
    }

    [Fact]
    public async Task Terminal_conflict_read_back_with_wrong_fingerprint_is_not_accepted()
    {
        var scenario = new Scenario();
        GenerationJobDto? terminal = null;
        ForceTerminalConflict(scenario, onTerminal: value => terminal = value);
        scenario.Repository.LookupOverride = (_, _) =>
        {
            if (terminal is null) return null;
            var differentHash = terminal.InputFingerprint[0] == 'a'
                ? new string('b', 64) : new string('a', 64);
            return MutateIdentity(terminal, fingerprint: differentHash);
        };

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.NotNull(terminal);
        Assert.Equal(GenerationOperationStatus.RevisionConflict, result.Status);
        Assert.Null(result.Job);
    }

    [Fact]
    public async Task Terminal_conflict_read_back_exact_terminal_is_reconciled()
    {
        var scenario = new Scenario();
        GenerationJobDto? terminal = null;
        ForceTerminalConflict(scenario, onTerminal: value => terminal = value);
        scenario.Repository.LookupOverride = (_, _) => terminal;

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.NotNull(terminal);
        Assert.Equal(GenerationJobStates.Failed, terminal!.State);
        Assert.Equal(GenerationOperationStatus.Accepted, result.Status);
        Assert.Same(terminal, result.Job);
    }

    [Fact]
    public async Task Terminal_conflict_missing_read_back_remains_a_conflict()
    {
        var scenario = new Scenario();
        ForceTerminalConflict(scenario);
        scenario.Repository.LookupOverride = (_, _) => null;

        var result = await scenario.Orchestrator.StartOrReplayAsync(Request(), CancellationToken.None);

        Assert.Equal(GenerationOperationStatus.RevisionConflict, result.Status);
        Assert.Null(result.Job);
    }

    private static void ForceTerminalConflict(
        Scenario scenario,
        Action<GenerationJobDto>? onRunning = null,
        Action<GenerationJobDto>? onTerminal = null,
        bool persistRunning = true)
    {
        scenario.Repository.TransitionOverride = (_, proposed) =>
        {
            if (proposed.State == GenerationJobStates.Running)
            {
                // The override bypasses FakeRepository's usual persistence path.
                // Persist RUNNING for terminal-CAS tests so the final transition
                // reaches the conflict callback; retain a stale-QUEUED scenario above.
                if (persistRunning)
                    scenario.Repository.PersistRunningForTest(proposed);
                onRunning?.Invoke(proposed);
                return new GenerationJobTransitionResult(GenerationJobTransitionStatus.Transitioned, proposed);
            }

            onTerminal?.Invoke(proposed);
            return new GenerationJobTransitionResult(GenerationJobTransitionStatus.Conflict);
        };
    }

    private static GenerationJobDto MutateIdentity(
        GenerationJobDto job, Guid? projectId = null,
        Guid? jobId = null, string? fingerprint = null)
    {
        var project = projectId ?? job.ProjectId;
        var hash = fingerprint ?? job.InputFingerprint;
        return new GenerationJobDto
        {
            SchemaVersion = job.SchemaVersion,
            ProjectId = project,
            LandRevisionId = job.LandRevisionId,
            RequirementsRevisionId = job.RequirementsRevisionId,
            JobId = jobId ?? job.JobId,
            CorrelationId = job.CorrelationId,
            Seed = job.Seed,
            State = job.State,
            InputFingerprint = hash,
            Idempotency = new JobIdempotencyDto
            {
                Key = job.Idempotency.Key,
                ProjectId = project,
                Operation = job.Idempotency.Operation,
                InputFingerprint = hash,
                Seed = job.Seed,
            },
            CreatedAtUtc = job.CreatedAtUtc,
            StartedAtUtc = job.StartedAtUtc,
            CompletedAtUtc = job.CompletedAtUtc,
            Result = job.Result,
            Failure = job.Failure,
        };
    }

    private sealed class FakeUser : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId => ActorId;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public Guid GetRequiredUserId() => ActorId;
    }

    private sealed class FakeAuthorization : IGenerationAuthorizationPort
    {
        public bool Allow { get; set; } = true;
        public int Calls { get; private set; }

        public Task<GenerationAuthorizationResult> AuthorizeOwnerAsync(
            Guid projectId, Guid authenticatedActorId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Allow
                ? new GenerationAuthorizationResult(GenerationAuthorizationStatus.Authorized,
                    new GenerationAuthorizationSnapshot(projectId, authenticatedActorId, 1))
                : new GenerationAuthorizationResult(GenerationAuthorizationStatus.Denied));
        }
    }

    private sealed class FakeInputContext : IGenerationInputContextPort
    {
        public int ResolveCalls { get; private set; }
        public bool RevisionsCurrent { get; set; } = true;
        public GenerationInputDto? ResolvedInput { get; set; }

        public Task<GenerationInputResolution> ResolveAsync(
            GenerationAuthorizationSnapshot authorization,
            Guid? expectedLandRevisionId,
            Guid? expectedRequirementsRevisionId,
            int seed,
            CancellationToken cancellationToken)
        {
            ResolveCalls++;
            return Task.FromResult(new GenerationInputResolution(GenerationInputResolutionStatus.Ready, ResolvedInput ?? ValidInput()));
        }

        public Task<bool> AreRevisionsCurrentAsync(
            GenerationAuthorizationSnapshot authorization, Guid landRevisionId,
            Guid requirementsRevisionId, CancellationToken cancellationToken) =>
            Task.FromResult(RevisionsCurrent);
    }

    private sealed class FakeEngine : IGenerationEngineClient
    {
        public int Calls { get; private set; }
        public Func<GenerationInputDto, CancellationToken, Task<GenerationResultDto>> Execute { get; set; } =
            (_, _) => Task.FromResult(NeedsReview());

        public Task<GenerationResultDto> GenerateAsync(GenerationInputDto input, CancellationToken cancellationToken)
        {
            Calls++;
            return Execute(input, cancellationToken);
        }
    }

    private sealed class FakeEvidenceVerifier : IGenerationAlternativeEvidenceVerifier
    {
        public int Calls { get; private set; }
        public int RejectAtCall { get; set; }
        public Exception? Error { get; set; }
        public List<GenerationAuthorizationSnapshot> Scopes { get; } = [];

        public Task<bool> VerifyAsync(
            GenerationAuthorizationSnapshot authorization,
            GenerationInputDto input,
            GenerationAlternativeDto alternative,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Scopes.Add(authorization);
            if (Error is not null) throw Error;
            // Synthetic verifier exercises orchestration behavior only. It does NOT
            // provide or emulate authoritative M3/M7 persisted validation evidence.
            return Task.FromResult(Calls != RejectAtCall &&
                alternative.ProjectId == input.ProjectId &&
                alternative.LandRevisionId == input.LandRevisionId &&
                alternative.RequirementsRevisionId == input.RequirementsRevisionId &&
                alternative.Validation.CandidateId == alternative.Geometry.PlanId);
        }
    }

    private sealed class FakeRepository : IGenerationJobRepository
    {
        public bool ReplayCreated { get; set; }
        public Func<GenerationJobDto, GenerationJobCreateResult>? CreateOverride { get; set; }
        public Func<GenerationJobDto, GenerationJobDto, GenerationJobTransitionResult>? TransitionOverride { get; set; }
        public Func<Guid, Guid, GenerationJobDto?>? LookupOverride { get; set; }
        public List<string> States { get; } = [];
        private GenerationJobDto? _current;

        // Only used by terminal-conflict fixtures. A TransitionOverride returns
        // before the fake's normal _current assignment, unlike a durable repository.
        public void PersistRunningForTest(GenerationJobDto running)
        {
            if (_current?.State != GenerationJobStates.Queued ||
                _current.JobId != running.JobId ||
                running.State != GenerationJobStates.Running)
                throw new InvalidOperationException("Invalid synthetic RUNNING transition");

            _current = running;
            States.Add(running.State);
        }

        public List<GenerationAuthorizationSnapshot> WriteScopes { get; } = [];
        public List<GenerationAuthorizationSnapshot> ReadScopes { get; } = [];

        public Task<GenerationJobCreateResult> TryCreateQueuedAsync(
            GenerationJobDto queuedJob, GenerationAuthorizationSnapshot authorization, CancellationToken cancellationToken)
        {
            WriteScopes.Add(authorization);
            GenerationContractValidation.Validate(queuedJob);
            _current = queuedJob;
            States.Add(queuedJob.State);
            if (CreateOverride is not null)
                return Task.FromResult(CreateOverride(queuedJob));
            return Task.FromResult(new GenerationJobCreateResult(
                ReplayCreated ? GenerationJobCreateStatus.Replayed : GenerationJobCreateStatus.Created, queuedJob));
        }

        public Task<GenerationJobTransitionResult> TryTransitionAsync(
            GenerationJobDto previous, GenerationJobDto proposed,
            GenerationAuthorizationSnapshot authorization, CancellationToken cancellationToken)
        {
            WriteScopes.Add(authorization);
            if (_current is null || _current.JobId != previous.JobId || _current.State != previous.State)
                return Task.FromResult(new GenerationJobTransitionResult(GenerationJobTransitionStatus.Conflict));
            GenerationContractValidation.ValidateJobUpdate(previous, proposed);
            if (TransitionOverride is not null)
                return Task.FromResult(TransitionOverride(previous, proposed));
            _current = proposed;
            States.Add(proposed.State);
            return Task.FromResult(new GenerationJobTransitionResult(GenerationJobTransitionStatus.Transitioned, proposed));
        }

        public Task<GenerationJobDto?> GetByIdAsync(
            GenerationAuthorizationSnapshot authorization, Guid jobId, CancellationToken cancellationToken)
        {
            ReadScopes.Add(authorization);
            return Task.FromResult(LookupOverride is not null ? LookupOverride(authorization.ProjectId, jobId) :
                _current is { } current && current.ProjectId == authorization.ProjectId && current.JobId == jobId
                ? current : null);
        }
    }
}
