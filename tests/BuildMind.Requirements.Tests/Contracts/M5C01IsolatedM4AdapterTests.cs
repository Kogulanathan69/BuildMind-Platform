using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class M5C01IsolatedM4AdapterTests
{
    private sealed class AtomicFake : IM5C01AuthoritativeAtomicPort
    {
        public int Writes { get; private set; }
        public int Reconciliations { get; private set; }
        public M5C01Outcome? WriteResult { get; set; }
        public M5C01Outcome? ReadResult { get; set; }
        public Task<M5C01Outcome> ExecuteAuthorizedOnceAsync(M5C01PreparedCommand c, CancellationToken t)
        { Writes++; return Task.FromResult(WriteResult!); }
        public Task<M5C01Outcome> ReconcileAuthorizedReadOnlyAsync(Guid p, Guid o, string f, CancellationToken t)
        { Reconciliations++; return Task.FromResult(ReadResult!); }
    }

    private static M5C01PreparedCommand CreateCommand()
    {
        var project = Guid.NewGuid();
        var content = new RequirementContent(1, [], [], [], null);
        var revision = new RequirementRevision(Guid.NewGuid(), project, 1, "schema", "catalogue", content, DateTimeOffset.UtcNow);
        return new M5C01PreparedCommand(
            new ProjectAuthorizationSnapshot(project, Guid.NewGuid(), new AuthorizationVersion(1)),
            Guid.NewGuid(), null, revision);
    }

    [Fact]
    public async Task ConfirmedSave_CallsAtomicBoundaryExactlyOnce()
    {
        var command = CreateCommand();
        var fake = new AtomicFake { WriteResult = new M5C01Outcome(M5C01OutcomeKind.Saved, command.Revision.Id) };
        var actual = await new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(command, CancellationToken.None);
        Assert.Equal(M5C01OutcomeKind.Saved, actual.Kind);
        Assert.Equal(1, fake.Writes);
    }

    [Fact]
    public async Task UnknownCommit_NeverRetriesOrClaimsSuccess()
    {
        var fake = new AtomicFake { WriteResult = new M5C01Outcome(M5C01OutcomeKind.CommitOutcomeUnknown) };
        var result = await new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(CreateCommand(), CancellationToken.None);
        Assert.Equal(M5C01OutcomeKind.CommitOutcomeUnknown, result.Kind);
        Assert.Equal(1, fake.Writes);
        Assert.Equal(0, fake.Reconciliations);
    }

    [Fact]
    public async Task FingerprintConflict_IsNotReplayed()
    {
        var fake = new AtomicFake { WriteResult = new M5C01Outcome(M5C01OutcomeKind.FingerprintConflict) };
        var result = await new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(CreateCommand(), CancellationToken.None);
        Assert.Equal(M5C01OutcomeKind.FingerprintConflict, result.Kind);
        Assert.Equal(1, fake.Writes);
    }

    [Fact]
    public async Task MismatchedConfirmedReceipt_FailsClosedWithoutRetry()
    {
        var fake = new AtomicFake { WriteResult = new M5C01Outcome(M5C01OutcomeKind.Saved, Guid.NewGuid()) };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(CreateCommand(), CancellationToken.None));
        Assert.Equal(1, fake.Writes);
    }

    [Fact]
    public async Task ReadReconciliation_IsReadOnly()
    {
        var command = CreateCommand();
        var fake = new AtomicFake { ReadResult = new M5C01Outcome(M5C01OutcomeKind.CommitOutcomeUnknown) };
        var result = await new M5C01IsolatedM4Adapter(fake).ReconcileReadOnlyAsync(
            command.Authority.ProjectId, command.OperationId, command.Fingerprint, CancellationToken.None);
        Assert.Equal(M5C01OutcomeKind.CommitOutcomeUnknown, result.Kind);
        Assert.Equal(0, fake.Writes);
        Assert.Equal(1, fake.Reconciliations);
    }

    [Fact]
    public async Task InvalidFingerprint_StopsBeforeReconciliation()
    {
        var fake = new AtomicFake();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new M5C01IsolatedM4Adapter(fake).ReconcileReadOnlyAsync(
                Guid.NewGuid(), Guid.NewGuid(), "invalid", CancellationToken.None));
        Assert.Equal(0, fake.Reconciliations);
    }

    [Fact]
    public async Task CallerCancellation_PreventsWrite()
    {
        var command = CreateCommand();
        var fake = new AtomicFake();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(command, cts.Token));
        Assert.Equal(0, fake.Writes);
    }

    [Fact]
    public void MissingAtomicDependency_IsRejected() =>
        Assert.Throws<ArgumentNullException>(() => new M5C01IsolatedM4Adapter(null!));

    [Fact]
    public void Fingerprint_IsStableForSamePreparedCommand()
    {
        var c = CreateCommand();
        var replay = new M5C01PreparedCommand(c.Authority, c.OperationId, c.ExpectedRevisionId, c.Revision);
        Assert.Equal(c.Fingerprint, replay.Fingerprint);
    }

    [Fact]
    public void Fingerprint_DiffersForDifferentOperationId()
    {
        var c = CreateCommand();
        var altered = new M5C01PreparedCommand(c.Authority, Guid.NewGuid(), c.ExpectedRevisionId, c.Revision);
        Assert.NotEqual(c.Fingerprint, altered.Fingerprint);
    }
}