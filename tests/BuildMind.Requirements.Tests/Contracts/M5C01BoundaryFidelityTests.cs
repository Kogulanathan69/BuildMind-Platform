using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

// Isolated M5 boundary contract tests.
// These do NOT verify real MySQL C01-01 through C01-18.
public sealed class M5C01BoundaryFidelityTests
{
    private sealed class CapturePort : IM5C01AuthoritativeAtomicPort
    {
        public int Writes { get; private set; }
        public int Reads { get; private set; }

        public M5C01PreparedCommand? LastCommand { get; private set; }
        public CancellationToken LastWriteToken { get; private set; }

        public Guid LastProject { get; private set; }
        public Guid LastOperation { get; private set; }
        public string? LastFingerprint { get; private set; }
        public CancellationToken LastReadToken { get; private set; }

        public M5C01Outcome? WriteResult { get; set; }
        public M5C01Outcome? ReadResult { get; set; }

        public Task<M5C01Outcome> ExecuteAuthorizedOnceAsync(
            M5C01PreparedCommand command,
            CancellationToken token)
        {
            Writes++;
            LastCommand = command;
            LastWriteToken = token;
            return Task.FromResult(WriteResult!);
        }

        public Task<M5C01Outcome> ReconcileAuthorizedReadOnlyAsync(
            Guid projectId,
            Guid operationId,
            string fingerprint,
            CancellationToken token)
        {
            Reads++;
            LastProject = projectId;
            LastOperation = operationId;
            LastFingerprint = fingerprint;
            LastReadToken = token;
            return Task.FromResult(ReadResult!);
        }
    }

    private static M5C01PreparedCommand Command()
    {
        var projectId = Guid.NewGuid();

        var revision = new RequirementRevision(
            Guid.NewGuid(),
            projectId,
            1,
            "schema-v1",
            "catalogue-v1",
            new RequirementContent(1, [], [], [], null),
            DateTimeOffset.UtcNow);

        var authority = new ProjectAuthorizationSnapshot(
            projectId,
            Guid.NewGuid(),
            new AuthorizationVersion(1));

        return new M5C01PreparedCommand(
            authority,
            Guid.NewGuid(),
            null,
            revision);
    }

    [Fact]
    public async Task Write_ForwardsExactImmutableCommandAndToken()
    {
        var command = Command();
        using var cts = new CancellationTokenSource();

        var fake = new CapturePort
        {
            WriteResult = new M5C01Outcome(
                M5C01OutcomeKind.Saved,
                command.Revision.Id)
        };

        var result = await new M5C01IsolatedM4Adapter(fake)
            .ExecuteOnceAsync(command, cts.Token);

        Assert.Same(command, fake.LastCommand);
        Assert.Equal(cts.Token, fake.LastWriteToken);
        Assert.Equal(command.Revision.Id, result.SavedRevisionId);
        Assert.Equal(1, fake.Writes);
        Assert.Equal(0, fake.Reads);
    }

    [Fact]
    public async Task Reconciliation_ForwardsExactIdentityAndToken()
    {
        var command = Command();
        using var cts = new CancellationTokenSource();

        var fake = new CapturePort
        {
            ReadResult = new M5C01Outcome(
                M5C01OutcomeKind.CommitOutcomeUnknown)
        };

        var result = await new M5C01IsolatedM4Adapter(fake)
            .ReconcileReadOnlyAsync(
                command.Authority.ProjectId,
                command.OperationId,
                command.Fingerprint,
                cts.Token);

        Assert.Equal(command.Authority.ProjectId, fake.LastProject);
        Assert.Equal(command.OperationId, fake.LastOperation);
        Assert.Equal(command.Fingerprint, fake.LastFingerprint);
        Assert.Equal(cts.Token, fake.LastReadToken);
        Assert.Equal(M5C01OutcomeKind.CommitOutcomeUnknown, result.Kind);
        Assert.Equal(0, fake.Writes);
        Assert.Equal(1, fake.Reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmptyIdentity_NeverReachesM4(bool emptyProject)
    {
        var command = Command();
        var fake = new CapturePort();
        var adapter = new M5C01IsolatedM4Adapter(fake);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            adapter.ReconcileReadOnlyAsync(
                emptyProject ? Guid.Empty : command.Authority.ProjectId,
                emptyProject ? command.OperationId : Guid.Empty,
                command.Fingerprint,
                CancellationToken.None));

        Assert.Equal(0, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }

    [Fact]
    public async Task UppercaseFingerprint_IsRejectedBeforeM4()
    {
        var command = Command();
        var fake = new CapturePort();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new M5C01IsolatedM4Adapter(fake).ReconcileReadOnlyAsync(
                command.Authority.ProjectId,
                command.OperationId,
                new string('A', 64),
                CancellationToken.None));

        Assert.Equal(0, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }

    [Fact]
    public async Task NullWriteReceipt_FailsClosedWithoutRetry()
    {
        var fake = new CapturePort { WriteResult = null };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(
                Command(), CancellationToken.None));

        Assert.Equal(1, fake.Writes);
        Assert.Equal(0, fake.Reads);
    }

    [Fact]
    public async Task WrongConfirmedReplayReceipt_FailsClosed()
    {
        var fake = new CapturePort
        {
            WriteResult = new M5C01Outcome(
                M5C01OutcomeKind.ConfirmedReplay,
                Guid.NewGuid())
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M5C01IsolatedM4Adapter(fake).ExecuteOnceAsync(
                Command(), CancellationToken.None));

        Assert.Equal(1, fake.Writes);
        Assert.Equal(0, fake.Reads);
    }

    [Fact]
    public async Task NullReconciliationReceipt_FailsClosedWithoutWrite()
    {
        var command = Command();
        var fake = new CapturePort { ReadResult = null };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M5C01IsolatedM4Adapter(fake).ReconcileReadOnlyAsync(
                command.Authority.ProjectId,
                command.OperationId,
                command.Fingerprint,
                CancellationToken.None));

        Assert.Equal(1, fake.Reads);
        Assert.Equal(0, fake.Writes);
    }
}