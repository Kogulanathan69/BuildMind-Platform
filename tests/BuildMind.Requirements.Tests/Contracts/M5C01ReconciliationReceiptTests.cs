using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class M5C01ReconciliationReceiptTests
{
    private sealed class DurableFake : IM5C01AuthoritativeAtomicPort
    {
        public M5C01Outcome? Response { get; init; }
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public Task<M5C01Outcome> ExecuteAuthorizedOnceAsync(M5C01PreparedCommand command, CancellationToken token)
        { Writes++; throw new InvalidOperationException("Reconciliation must not write."); }
        public Task<M5C01Outcome> ReconcileAuthorizedReadOnlyAsync(Guid projectId, Guid operationId, string fingerprint, CancellationToken token)
        { Reads++; return Task.FromResult(Response!); }
    }

    private static M5C01PreparedCommand Command()
    {
        var project = Guid.NewGuid();
        var revision = new RequirementRevision(Guid.NewGuid(), project, 1, "schema", "catalogue",
            new RequirementContent(1, [], [], [], null), DateTimeOffset.UtcNow);
        return new M5C01PreparedCommand(
            new ProjectAuthorizationSnapshot(project, Guid.NewGuid(), new AuthorizationVersion(1)),
            Guid.NewGuid(), null, revision);
    }

    [Theory]
    [InlineData(M5C01OutcomeKind.Saved)]
    [InlineData(M5C01OutcomeKind.ConfirmedReplay)]
    public async Task WrongSuccessfulRevision_StopsWithoutWrite(M5C01OutcomeKind kind)
    {
        var fake = new DurableFake { Response = new M5C01Outcome(kind, Guid.NewGuid()) };
        var adapter = new M5C01IsolatedM4Adapter(fake);
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.ReconcileVerifiedAsync(
            Command(), CancellationToken.None));
        Assert.Equal(1, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }

    [Theory]
    [InlineData(M5C01OutcomeKind.Saved)]
    [InlineData(M5C01OutcomeKind.ConfirmedReplay)]
    public async Task MatchingSuccessfulRevision_IsPreserved(M5C01OutcomeKind kind)
    {
        var command = Command();
        var fake = new DurableFake { Response = new M5C01Outcome(kind, command.Revision.Id) };
        var result = await new M5C01IsolatedM4Adapter(fake).ReconcileVerifiedAsync(command, CancellationToken.None);
        Assert.Equal(command.Revision.Id, result.SavedRevisionId);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(0, fake.Writes);
        Assert.Equal(1, fake.Reads);
    }

    [Theory]
    [InlineData(M5C01OutcomeKind.CommitOutcomeUnknown)]
    [InlineData(M5C01OutcomeKind.AccessDenied)]
    [InlineData(M5C01OutcomeKind.AuthorizationChanged)]
    [InlineData(M5C01OutcomeKind.FingerprintConflict)]
    [InlineData(M5C01OutcomeKind.DependencyUnavailable)]
    public async Task NonSuccessReceipt_IsPreservedWithoutWrite(M5C01OutcomeKind kind)
    {
        var fake = new DurableFake { Response = new M5C01Outcome(kind) };
        var result = await new M5C01IsolatedM4Adapter(fake).ReconcileVerifiedAsync(Command(), CancellationToken.None);
        Assert.Equal(kind, result.Kind);
        Assert.Null(result.SavedRevisionId);
        Assert.Equal(1, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }

    [Fact]
    public async Task NullAuthoritativeResponse_FailsClosed()
    {
        var fake = new DurableFake { Response = null };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M5C01IsolatedM4Adapter(fake).ReconcileVerifiedAsync(Command(), CancellationToken.None));
        Assert.Equal(1, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }

    [Fact]
    public async Task Cancellation_PreventsReconciliation()
    {
        var fake = new DurableFake { Response = new M5C01Outcome(M5C01OutcomeKind.CommitOutcomeUnknown) };
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M5C01IsolatedM4Adapter(fake).ReconcileVerifiedAsync(Command(), cts.Token));
        Assert.Equal(0, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }
}
