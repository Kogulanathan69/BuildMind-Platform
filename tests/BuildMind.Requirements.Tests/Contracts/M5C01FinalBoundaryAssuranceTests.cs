using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

/// <summary>
/// M5 isolated contract checks only. These do NOT test M4 transaction or durable MySQL state.
/// </summary>
public sealed class M5C01FinalBoundaryAssuranceTests
{
    private sealed class CountingPort : IM5C01AuthoritativeAtomicPort
    {
        public int Writes { get; private set; }
        public int Reads { get; private set; }
        public Func<M5C01PreparedCommand, CancellationToken, Task<M5C01Outcome>>? OnWrite { get; init; }
        public Func<Guid, Guid, string, CancellationToken, Task<M5C01Outcome>>? OnRead { get; init; }
        public Task<M5C01Outcome> ExecuteAuthorizedOnceAsync(M5C01PreparedCommand cmd, CancellationToken token)
        {
            Writes++;
            return OnWrite is not null ? OnWrite(cmd, token) : Task.FromResult(new M5C01Outcome(M5C01OutcomeKind.CommitOutcomeUnknown));
        }
        public Task<M5C01Outcome> ReconcileAuthorizedReadOnlyAsync(Guid project, Guid operation, string fingerprint, CancellationToken token)
        {
            Reads++;
            return OnRead is not null ? OnRead(project, operation, fingerprint, token) : Task.FromResult(new M5C01Outcome(M5C01OutcomeKind.CommitOutcomeUnknown));
        }
    }

    private static M5C01PreparedCommand Command()
    {
        Guid project = Guid.NewGuid();
        var revision = new RequirementRevision(Guid.NewGuid(), project, 1, "schema", "catalogue",
            new RequirementContent(1, [], [], [], null), DateTimeOffset.UtcNow);
        return new M5C01PreparedCommand(
            new ProjectAuthorizationSnapshot(project, Guid.NewGuid(), new AuthorizationVersion(1)),
            Guid.NewGuid(), null, revision);
    }

    [Theory]
    [InlineData(M5C01OutcomeKind.AccessDenied)]
    [InlineData(M5C01OutcomeKind.AuthorizationChanged)]
    [InlineData(M5C01OutcomeKind.RequirementRevisionConflict)]
    [InlineData(M5C01OutcomeKind.FingerprintConflict)]
    [InlineData(M5C01OutcomeKind.IntegrityFailure)]
    [InlineData(M5C01OutcomeKind.DependencyUnavailable)]
    [InlineData(M5C01OutcomeKind.DependencyTimeout)]
    [InlineData(M5C01OutcomeKind.CommitOutcomeUnknown)]
    public async Task WriteFailure_IsNotRetriedAndNeverDisclosesRevision(M5C01OutcomeKind kind)
    {
        var fake = new CountingPort { OnWrite = (_, _) => Task.FromResult(new M5C01Outcome(kind)) };
        var outcome = await new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(Command(), CancellationToken.None);
        Assert.Equal(kind, outcome.Kind);
        Assert.Null(outcome.SavedRevisionId);
        Assert.Equal(1, fake.Writes);
        Assert.Equal(0, fake.Reads);
    }

    [Fact]
    public async Task WriteException_IsNotReplayedOrConvertedIntoSuccess()
    {
        var fake = new CountingPort { OnWrite = (_, _) => throw new InvalidOperationException("unverified commit") };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(Command(), CancellationToken.None));
        Assert.Equal(1, fake.Writes);
        Assert.Equal(0, fake.Reads);
    }

    [Fact]
    public async Task ReconciliationException_IsNotConvertedIntoSuccessOrWrite()
    {
        var command = Command();
        var fake = new CountingPort { OnRead = (_, _, _, _) => throw new InvalidOperationException("unavailable journal") };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M5C01IsolatedM4Adapter(fake).ReconcileVerifiedAsync(command, CancellationToken.None));
        Assert.Equal(1, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }

    [Fact]
    public async Task ReconciliationDoesNotFallbackToWrite_WhenOutcomeUnknown()
    {
        var command = Command();
        var fake = new CountingPort();
        var outcome = await new M5C01IsolatedM4Adapter(fake).ReconcileVerifiedAsync(command, CancellationToken.None);
        Assert.Equal(M5C01OutcomeKind.CommitOutcomeUnknown, outcome.Kind);
        Assert.Null(outcome.SavedRevisionId);
        Assert.Equal(1, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }
}