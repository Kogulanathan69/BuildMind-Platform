using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

// M5 isolated draft-contract regression tests.
// These do not establish compatibility with the M4 canonical profile.
public sealed class M5C01ReplayRegressionTests
{
    private static readonly Guid ProjectId =
        Guid.Parse("10000000-0000-0000-0000-000000000001");

    private static readonly Guid ActorId =
        Guid.Parse("20000000-0000-0000-0000-000000000002");

    private static readonly Guid OperationId =
        Guid.Parse("30000000-0000-0000-0000-000000000003");

    private static readonly Guid RevisionId =
        Guid.Parse("40000000-0000-0000-0000-000000000004");

    private static readonly DateTimeOffset Timestamp =
        new(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);

    private static M5C01PreparedCommand Make(
        Guid? revisionId = null,
        DateTimeOffset? timestamp = null,
        int floorCount = 1,
        Guid? operationId = null)
    {
        var authority = new ProjectAuthorizationSnapshot(
            ProjectId, ActorId, new AuthorizationVersion(1));

        var content = new RequirementContent(
            floorCount, [], [], [], null);

        var revision = new RequirementRevision(
            revisionId ?? RevisionId,
            ProjectId,
            1,
            "schema-v1",
            "catalogue-v1",
            content,
            timestamp ?? Timestamp);

        return new M5C01PreparedCommand(
            authority,
            operationId ?? OperationId,
            null,
            revision);
    }

    [Fact]
    public void InitialRevision_NullExpectedRevision_IsAccepted()
    {
        var command = Make();

        Assert.Null(command.ExpectedRevisionId);
        Assert.Equal(1, command.Revision.RevisionNumber);
    }

    [Fact]
    public void SameImmutableCommand_ReusesStableFingerprint()
    {
        var command = Make();

        Assert.Equal(command.Fingerprint, command.Fingerprint);
        Assert.Equal(command.Fingerprint, Make().Fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", command.Fingerprint);
    }

    [Fact]
    public void SameOperation_DifferentRevisionId_ChangesDraftFingerprint()
    {
        var original = Make();

        var regenerated = Make(
            revisionId: Guid.Parse(
                "40000000-0000-0000-0000-000000000099"));

        Assert.Equal(original.OperationId, regenerated.OperationId);
        Assert.NotEqual(
            original.Fingerprint,
            regenerated.Fingerprint);
    }

    [Fact]
    public void SameOperation_DifferentTimestamp_ChangesDraftFingerprint()
    {
        var original = Make();
        var regenerated = Make(timestamp: Timestamp.AddTicks(1));

        Assert.Equal(original.OperationId, regenerated.OperationId);
        Assert.NotEqual(
            original.Fingerprint,
            regenerated.Fingerprint);
    }

    [Fact]
    public void SameOperation_DifferentPayload_ChangesDraftFingerprint()
    {
        var original = Make(floorCount: 1);
        var conflicting = Make(floorCount: 2);

        Assert.Equal(original.OperationId, conflicting.OperationId);
        Assert.NotEqual(
            original.Fingerprint,
            conflicting.Fingerprint);
    }

    [Fact]
    public void UnknownCommit_CannotBeReportedAsSuccess()
    {
        var outcome = new M5C01Outcome(
            M5C01OutcomeKind.CommitOutcomeUnknown);

        Assert.Null(outcome.SavedRevisionId);
        Assert.NotEqual(M5C01OutcomeKind.Saved, outcome.Kind);
        Assert.NotEqual(
            M5C01OutcomeKind.ConfirmedReplay,
            outcome.Kind);
    }
}