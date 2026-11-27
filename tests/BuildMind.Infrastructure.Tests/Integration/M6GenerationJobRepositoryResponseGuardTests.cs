using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Generation.Services;

namespace BuildMind.Infrastructure.Tests.Integration;

/// <summary>
/// Fast M6 safety checks for untrusted persistence-adapter responses. These do not exercise
/// M4's canonical MySQL locks, uniqueness constraint, or transaction isolation.
/// </summary>
public sealed class M6GenerationJobRepositoryResponseGuardTests
{
    private static readonly Guid Project = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OtherProject = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Land = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid OtherLand = Guid.Parse("44444444-4444-4444-8444-444444444444");
    private static readonly Guid Requirements = Guid.Parse("55555555-5555-4555-8555-555555555555");
    private static readonly Guid OtherRequirements = Guid.Parse("66666666-6666-4666-8666-666666666666");
    private static readonly Guid JobId = Guid.Parse("77777777-7777-4777-8777-777777777777");
    private static readonly Guid OtherJobId = Guid.Parse("88888888-8888-4888-8888-888888888888");
    private static readonly Guid CorrelationId = Guid.Parse("99999999-9999-4999-8999-999999999999");
    private static readonly DateTimeOffset Created = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    private static GenerationJobDto Job(
        Guid? project = null, Guid? land = null, Guid? requirements = null,
        Guid? jobId = null, string key = "d05-replay-key", string? fingerprint = null,
        int seed = 42, string state = GenerationJobStates.Queued)
    {
        var id = project ?? Project;
        var hash = fingerprint ?? new string('a', 64);
        return new GenerationJobDto
        {
            SchemaVersion = GenerationJobWire.SchemaVersion,
            ProjectId = id,
            LandRevisionId = land ?? Land,
            RequirementsRevisionId = requirements ?? Requirements,
            JobId = jobId ?? JobId,
            CorrelationId = CorrelationId,
            Seed = seed,
            State = state,
            InputFingerprint = hash,
            Idempotency = new JobIdempotencyDto
            {
                Key = key,
                ProjectId = id,
                Operation = GenerationJobWire.Operation,
                InputFingerprint = hash,
                Seed = seed,
            },
            CreatedAtUtc = Created,
            StartedAtUtc = state == GenerationJobStates.Running ? Created.AddSeconds(1) : null,
            CompletedAtUtc = null,
            Result = null,
            Failure = null,
        };
    }

    [Fact]
    public void Exact_inserted_queued_snapshot_is_accepted()
    {
        var expected = Job();
        Assert.True(GenerationJobRepositoryResponseGuard.MatchesCreated(expected, Job()));
    }

    [Fact]
    public void Created_returning_a_different_job_id_is_blocked()
    {
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesCreated(Job(), Job(jobId: OtherJobId)));
    }

    [Fact]
    public void Created_returning_a_different_project_is_blocked()
    {
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesCreated(Job(), Job(project: OtherProject)));
    }

    [Fact]
    public void Replay_of_same_scoped_request_can_be_a_running_job()
    {
        Assert.True(GenerationJobRepositoryResponseGuard.MatchesReplay(
            Job(), Job(jobId: OtherJobId, state: GenerationJobStates.Running)));
    }

    [Fact]
    public void Replay_of_another_project_is_blocked()
    {
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesReplay(Job(), Job(project: OtherProject)));
    }

    [Fact]
    public void Replay_with_a_different_input_fingerprint_is_blocked()
    {
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesReplay(
            Job(), Job(fingerprint: new string('b', 64))));
    }

    [Fact]
    public void Replay_with_a_different_idempotency_key_is_blocked()
    {
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesReplay(Job(), Job(key: "different-key")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Replay_with_a_different_authoritative_revision_is_blocked(bool changeLand)
    {
        var other = changeLand ? Job(land: OtherLand) : Job(requirements: OtherRequirements);
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesReplay(Job(), other));
    }

    [Fact]
    public void Replay_with_a_different_seed_is_blocked()
    {
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesReplay(Job(), Job(seed: 43)));
    }

    [Fact]
    public void Lookup_is_scoped_to_both_project_and_job_id()
    {
        Assert.True(GenerationJobRepositoryResponseGuard.MatchesLookup(Project, JobId, Job()));
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesLookup(OtherProject, JobId, Job()));
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesLookup(Project, OtherJobId, Job()));
    }

    [Fact]
    public void Invalid_stored_snapshot_never_passes_guard()
    {
        var invalid = Job(fingerprint: "not-a-sha256");
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesCreated(Job(), invalid));
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesReplay(Job(), invalid));
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesLookup(Project, JobId, invalid));
    }

    [Fact]
    public void Null_stored_snapshot_never_passes_guard()
    {
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesCreated(Job(), null));
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesReplay(Job(), null));
        Assert.False(GenerationJobRepositoryResponseGuard.MatchesLookup(Project, JobId, null));
    }
}
