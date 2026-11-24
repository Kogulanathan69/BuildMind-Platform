using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class M5C01IsolatedReconciliationGuardTests
{
    private static ProjectAuthorizationSnapshot Snapshot(Guid project, Guid actor, long version) =>
        new(project, actor, new AuthorizationVersion(version));

    [Fact]
    public void SameScopeAndVersion_IsAllowed()
    {
        var project = Guid.NewGuid(); var actor = Guid.NewGuid();
        Assert.Null(M5C01IsolatedReconciliationGuard.EvaluateAuthority(
            Snapshot(project, actor, 4), Snapshot(project, actor, 4)));
    }

    [Fact]
    public void ChangedVersion_FailsClosed()
    {
        var project = Guid.NewGuid(); var actor = Guid.NewGuid();
        Assert.Equal(M5C01OutcomeKind.AuthorizationChanged,
            M5C01IsolatedReconciliationGuard.EvaluateAuthority(
                Snapshot(project, actor, 4), Snapshot(project, actor, 5)));
    }

    [Fact]
    public void ChangedActor_FailsClosed()
    {
        var project = Guid.NewGuid();
        Assert.Equal(M5C01OutcomeKind.AccessDenied,
            M5C01IsolatedReconciliationGuard.EvaluateAuthority(
                Snapshot(project, Guid.NewGuid(), 4), Snapshot(project, Guid.NewGuid(), 4)));
    }

    [Fact]
    public void ChangedProject_FailsClosed()
    {
        var actor = Guid.NewGuid();
        Assert.Equal(M5C01OutcomeKind.AccessDenied,
            M5C01IsolatedReconciliationGuard.EvaluateAuthority(
                Snapshot(Guid.NewGuid(), actor, 4), Snapshot(Guid.NewGuid(), actor, 4)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
    public void InvalidFingerprint_IsRejected(string value) =>
        Assert.Throws<ArgumentException>(() => M5C01IsolatedReconciliationGuard.ValidateFingerprint(value));

    [Fact]
    public void ValidFingerprint_IsAccepted() =>
        M5C01IsolatedReconciliationGuard.ValidateFingerprint(new string('a', 64));

    [Fact]
    public void UnknownCommit_NeedsReadOnlyReconciliation() =>
        Assert.True(M5C01IsolatedReconciliationGuard.NeedsAuthoritativeReconciliation(
            new M5C01Outcome(M5C01OutcomeKind.CommitOutcomeUnknown)));

    [Fact]
    public void DependencyTimeout_IsNotUnknownCommit() =>
        Assert.False(M5C01IsolatedReconciliationGuard.NeedsAuthoritativeReconciliation(
            new M5C01Outcome(M5C01OutcomeKind.DependencyTimeout)));

    [Theory]
    [InlineData(M5C01OutcomeKind.AccessDenied)]
    [InlineData(M5C01OutcomeKind.AuthorizationChanged)]
    [InlineData(M5C01OutcomeKind.FingerprintConflict)]
    [InlineData(M5C01OutcomeKind.IntegrityFailure)]
    [InlineData(M5C01OutcomeKind.CommitOutcomeUnknown)]
    public void FailureIsNeverConfirmedSuccess(M5C01OutcomeKind kind) =>
        Assert.False(M5C01IsolatedReconciliationGuard.IsConfirmedSuccess(new M5C01Outcome(kind)));
}