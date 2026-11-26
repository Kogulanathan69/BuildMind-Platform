using BuildMind.Application.Features.Requirements.Integration;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class M5C01IsolatedWorkflowTests
{
    [Fact]
    public void Success_RequiresRevisionIdentity() =>
        Assert.Throws<ArgumentException>(() => new M5C01Outcome(M5C01OutcomeKind.Saved));

    [Fact]
    public void ConfirmedReplay_RequiresRevisionIdentity() =>
        Assert.Throws<ArgumentException>(() => new M5C01Outcome(M5C01OutcomeKind.ConfirmedReplay));

    [Theory]
    [InlineData(M5C01OutcomeKind.AccessDenied)]
    [InlineData(M5C01OutcomeKind.AuthorizationChanged)]
    [InlineData(M5C01OutcomeKind.FingerprintConflict)]
    [InlineData(M5C01OutcomeKind.IntegrityFailure)]
    [InlineData(M5C01OutcomeKind.CommitOutcomeUnknown)]
    public void Failure_NeverExposesSavedRevision(M5C01OutcomeKind kind) =>
        Assert.Throws<ArgumentException>(() => new M5C01Outcome(kind, Guid.NewGuid()));

    [Fact]
    public void UnknownCommit_RemainsUnknown() =>
        Assert.Equal(M5C01OutcomeKind.CommitOutcomeUnknown,
            new M5C01Outcome(M5C01OutcomeKind.CommitOutcomeUnknown).Kind);

    [Fact]
    public void ValidSavedReceipt_KeepsRevisionIdentity()
    {
        var revision = Guid.NewGuid();
        Assert.Equal(revision, new M5C01Outcome(M5C01OutcomeKind.Saved, revision).SavedRevisionId);
    }
}