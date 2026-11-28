using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5RequirementsEvidenceBindingCandidateTests
{
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Plan = Guid.NewGuid();
    private static readonly Guid Candidate = Guid.NewGuid();
    private static readonly Guid Revision = Guid.NewGuid();

    private static readonly DateTimeOffset Now =
        new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);

    private static RequirementRevision Snapshot(
        int bedrooms = 3,
        long number = 2,
        Guid? project = null)
        => new(
            Revision,
            project ?? Project,
            number,
            "requirements-v1",
            "catalogue-v1",
            new RequirementContent(
                2,
                [
                    new RoomCount("bedroom", bedrooms),
                    new RoomCount("kitchen", 1)
                ]),
            Now);

    private static M5RequirementsEvidenceBindingCandidate Binding(
        RequirementRevision? snapshot = null)
        => M5RequirementsEvidenceBinding.Capture(
            snapshot ?? Snapshot(),
            Project,
            Plan,
            Candidate,
            1,
            "synthetic-approved-catalogue",
            "catalogue-v1",
            new string('A', 64));

    [Fact]
    public void EB01_identical_inputs_match_deterministically()
    {
        var first = Binding();
        var second = Binding();

        Assert.Equal(64, first.SnapshotSha256.Length);

        Assert.Equal(
            first.SnapshotSha256,
            second.SnapshotSha256);

        Assert.True(
            M5RequirementsEvidenceBinding.MatchesInputs(
                first, second));
    }

    [Theory]
    [InlineData("project")]
    [InlineData("plan")]
    [InlineData("candidate")]
    [InlineData("revision")]
    [InlineData("revision-number")]
    [InlineData("authorization-version")]
    [InlineData("schema")]
    [InlineData("catalogue-identity")]
    [InlineData("catalogue-version")]
    [InlineData("geometry")]
    [InlineData("snapshot")]
    public void EB02_changed_binding_is_rejected(string field)
    {
        var expected = Binding();

        var changed = field switch
        {
            "project" => expected with
            {
                ProjectId = Guid.NewGuid()
            },

            "plan" => expected with
            {
                PlanId = Guid.NewGuid()
            },

            "candidate" => expected with
            {
                CandidateId = Guid.NewGuid()
            },

            "revision" => expected with
            {
                RequirementsRevisionId = Guid.NewGuid()
            },

            "revision-number" => expected with
            {
                RequirementsRevisionNumber = 1
            },

            "authorization-version" => expected with
            {
                AuthorizationVersion = 2
            },

            "schema" => expected with
            {
                SchemaVersion = "wrong-schema"
            },

            "catalogue-identity" => expected with
            {
                CatalogueIdentity = "other-catalogue"
            },

            "catalogue-version" => expected with
            {
                CatalogueVersion = "old-catalogue"
            },

            "geometry" => expected with
            {
                GeometrySha256 = new string('B', 64)
            },

            "snapshot" => expected with
            {
                SnapshotSha256 = new string('C', 64)
            },

            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        Assert.False(
            M5RequirementsEvidenceBinding.MatchesInputs(
                expected, changed));
    }

    [Fact]
    public void EB03_content_tampering_changes_snapshot_digest()
    {
        var original = Binding(Snapshot(bedrooms: 3));
        var tampered = Binding(Snapshot(bedrooms: 4));

        Assert.Equal(
            original.RequirementsRevisionId,
            tampered.RequirementsRevisionId);

        Assert.NotEqual(
            original.SnapshotSha256,
            tampered.SnapshotSha256);

        Assert.False(
            M5RequirementsEvidenceBinding.MatchesInputs(
                original, tampered));
    }

    [Fact]
    public void EB04_invalid_context_is_rejected()
    {
        Assert.Throws<ArgumentException>(
            () => Binding(
                Snapshot(project: Guid.NewGuid())));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => M5RequirementsEvidenceBinding.Capture(
                Snapshot(),
                Project,
                Plan,
                Candidate,
                0,
                "catalogue",
                "catalogue-v1",
                new string('A', 64)));

        Assert.Throws<ArgumentException>(
            () => M5RequirementsEvidenceBinding.Capture(
                Snapshot(),
                Project,
                Plan,
                Candidate,
                1,
                "catalogue",
                "wrong-version",
                new string('A', 64)));

        Assert.Throws<ArgumentException>(
            () => M5RequirementsEvidenceBinding.Capture(
                Snapshot(),
                Project,
                Plan,
                Candidate,
                1,
                "catalogue",
                "catalogue-v1",
                "invalid-digest"));

        Assert.False(
            M5RequirementsEvidenceBinding.MatchesInputs(
                Binding(), null));

        Assert.False(
            M5RequirementsEvidenceBinding.MatchesInputs(
                null, null));
    }
}