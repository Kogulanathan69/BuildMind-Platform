using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

// Isolated, deterministic M5 draft-profile test vectors. NOT the jointly approved M4 fingerprint.
public sealed class M5C01FingerprintContractVectorsTests
{
    private static readonly Guid ProjectId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid ActorId = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid OperationId = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly Guid RevisionId = Guid.Parse("40000000-0000-0000-0000-000000000004");
    private static readonly DateTimeOffset Timestamp = new(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);

    private static M5C01PreparedCommand Make(
        Guid? actorId = null, long authVersion = 1, Guid? operationId = null,
        Guid? expectedId = null, int floorCount = 1,
        DateTimeOffset? timestamp = null, string? designMethod = null,
        string schemaVersion = "schema-v1")
    {
        var authority = new ProjectAuthorizationSnapshot(ProjectId, actorId ?? ActorId,
            new AuthorizationVersion(authVersion));
        var content = new RequirementContent(floorCount, [], [], [], designMethod);
        var revision = new RequirementRevision(RevisionId, ProjectId,
            expectedId is null ? 1 : 2, schemaVersion, "catalogue-v1", content, timestamp ?? Timestamp);
        return new M5C01PreparedCommand(authority, operationId ?? OperationId, expectedId, revision);
    }

    [Fact]
    public void Stable_vector_identical_inputs_produce_same_hash()
    {
        var first = Make();
        var second = Make();
        Assert.Equal(M5C01PreparedCommand.FingerprintProfile, "BuildMind.M5.C01.IsolatedDraft.V1");
        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", first.Fingerprint);
    }

    [Fact]
    public void Actor_identity_changes_fingerprint() =>
        Assert.NotEqual(Make().Fingerprint,
            Make(actorId: Guid.Parse("20000000-0000-0000-0000-000000000099")).Fingerprint);

    [Fact]
    public void Authorization_version_changes_fingerprint() =>
        Assert.NotEqual(Make().Fingerprint, Make(authVersion: 2).Fingerprint);

    [Fact]
    public void Operation_identity_changes_fingerprint() =>
        Assert.NotEqual(Make().Fingerprint,
            Make(operationId: Guid.Parse("30000000-0000-0000-0000-000000000099")).Fingerprint);

    [Fact]
    public void Expected_revision_changes_fingerprint()
    {
        var expectedA = Guid.Parse("50000000-0000-0000-0000-000000000005");
        var expectedB = Guid.Parse("50000000-0000-0000-0000-000000000006");
        Assert.NotEqual(Make(expectedId: expectedA).Fingerprint, Make(expectedId: expectedB).Fingerprint);
        Assert.NotEqual(Make().Fingerprint, Make(expectedId: expectedA).Fingerprint);
    }

    [Fact]
    public void Floor_count_changes_fingerprint() =>
        Assert.NotEqual(Make().Fingerprint, Make(floorCount: 2).Fingerprint);

    [Fact]
    public void Timestamp_changes_fingerprint() =>
        Assert.NotEqual(Make().Fingerprint, Make(timestamp: Timestamp.AddTicks(1)).Fingerprint);

    [Fact]
    public void Schema_version_changes_fingerprint() =>
        Assert.NotEqual(Make().Fingerprint, Make(schemaVersion: "schema-v2").Fingerprint);

    [Fact]
    public void Null_and_valid_design_method_are_distinct() =>
        Assert.NotEqual(Make(designMethod: null).Fingerprint, Make(designMethod: "METHOD_A").Fingerprint);
}