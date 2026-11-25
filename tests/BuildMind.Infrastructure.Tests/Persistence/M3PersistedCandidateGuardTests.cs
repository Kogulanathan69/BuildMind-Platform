using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3PersistedCandidateGuardTests
{
    private static readonly DateTimeOffset Now = new(
        2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Exact_pending_candidate_before_expiry_is_eligible()
    {
        var candidate = Candidate();

        Assert.Equal(
            M3PersistedCandidateState.Eligible,
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    [Fact]
    public void Exact_expiry_instant_is_not_eligible()
    {
        var candidate = Candidate(expiresAtUtc: Now);

        Assert.Equal(
            M3PersistedCandidateState.ExpiryReached,
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    [Fact]
    public void One_microsecond_before_expiry_remains_eligible()
    {
        var candidate = Candidate(expiresAtUtc: Now.AddTicks(10));

        Assert.Equal(
            M3PersistedCandidateState.Eligible,
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    [Theory]
    [InlineData(CandidatePreviewStatus.Applied,
        (int)M3PersistedCandidateState.AlreadyApplied)]
    [InlineData(CandidatePreviewStatus.Rejected,
        (int)M3PersistedCandidateState.AlreadyRejected)]
    [InlineData(CandidatePreviewStatus.Expired,
        (int)M3PersistedCandidateState.AlreadyExpired)]
    public void Valid_terminal_state_is_classified(
        CandidatePreviewStatus status,
        int expectedState)
    {
        var candidate = Candidate(
            status: status,
            appliedRevisionId: status == CandidatePreviewStatus.Applied
                ? Guid.NewGuid()
                : null);

        Assert.Equal((M3PersistedCandidateState)expectedState,
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    [Theory]
    [InlineData("project")]
    [InlineData("plan")]
    [InlineData("candidate")]
    [InlineData("owner")]
    [InlineData("base")]
    [InlineData("land")]
    [InlineData("requirements")]
    [InlineData("hash")]
    [InlineData("validation")]
    public void Any_exact_binding_mismatch_is_rejected(string field)
    {
        var candidate = Candidate();
        var expected = Expect(candidate) with
        {
            ProjectId = field == "project" ? Guid.NewGuid() : candidate.ProjectId,
            PlanId = field == "plan" ? Guid.NewGuid() : candidate.PlanId,
            CandidateId = field == "candidate" ? Guid.NewGuid() : candidate.CandidateId,
            TrustedActorId = field == "owner" ? Guid.NewGuid() : candidate.OwnerId,
            BaseRevisionId = field == "base" ? Guid.NewGuid() : candidate.BaseRevisionId,
            LandRevisionId = field == "land" ? Guid.NewGuid() : candidate.LandRevisionId,
            RequirementsRevisionId = field == "requirements" ? Guid.NewGuid() : candidate.RequirementsRevisionId,
            GeometryHash = field == "hash" ? Hash("{\"different\":true}") : candidate.GeometryHash,
            ValidationId = field == "validation" ? Guid.NewGuid() : candidate.ValidationId
        };

        Assert.Equal(M3PersistedCandidateState.BindingMismatch,
            M3PersistedCandidateGuard.Evaluate(
                candidate, expected, Now));
    }

    [Fact]
    public void Tampered_geometry_is_an_integrity_failure()
    {
        var candidate = Candidate(
            persistedGeometryJson: "{\"tampered\":true}");

        Assert.Throws<InvalidDataException>(() =>
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("not-json")]
    public void Invalid_issue_code_evidence_is_rejected(string json)
    {
        var candidate = Candidate(issueCodesJson: json);

        Assert.Throws<InvalidDataException>(() =>
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    [Fact]
    public void Applied_state_requires_applied_revision()
    {
        var candidate = Candidate(status: CandidatePreviewStatus.Applied);

        Assert.Throws<InvalidDataException>(() =>
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    [Fact]
    public void Non_applied_state_refuses_applied_revision()
    {
        var candidate = Candidate(
            appliedRevisionId: Guid.NewGuid());

        Assert.Throws<InvalidDataException>(() =>
            M3PersistedCandidateGuard.Evaluate(
                candidate, Expect(candidate), Now));
    }

    private static PlanEditCandidateRecord Candidate(
        CandidatePreviewStatus status = CandidatePreviewStatus.Pending,
        DateTimeOffset? expiresAtUtc = null,
        Guid? appliedRevisionId = null,
        string? persistedGeometryJson = null,
        string issueCodesJson = "[]")
    {
        const string geometry = "{\"x\":1.00}";
        var hash = Hash(geometry);

        return new PlanEditCandidateRecord
        {
            ProjectId = Guid.NewGuid(),
            PlanId = Guid.NewGuid(),
            CandidateId = Guid.NewGuid(),
            OwnerId = Guid.NewGuid(),
            BaseRevisionId = Guid.NewGuid(),
            LandRevisionId = Guid.NewGuid(),
            RequirementsRevisionId = Guid.NewGuid(),
            CommandId = Guid.NewGuid(),
            GeometryJson = persistedGeometryJson ?? geometry,
            GeometryHash = hash,
            GeometrySchemaVersion = "synthetic-v1",
            ValidationId = Guid.NewGuid(),
            ValidatorVersion = "validator-v1",
            ValidationGeometryHash = hash,
            GeometryValid = true,
            RequirementsMatch = true,
            RegulatoryEvidenceStatus = "VERIFIED",
            HasBlockingIssues = false,
            ValidationIssueCodesJson = issueCodesJson,
            ValidatedAtUtc = Now.AddMinutes(-2),
            CreatedAtUtc = Now.AddMinutes(-1),
            ExpiresAtUtc = expiresAtUtc ?? Now.AddMinutes(14),
            Status = status,
            AppliedRevisionId = appliedRevisionId
        };
    }

    private static M3PersistedCandidateExpectation Expect(
        PlanEditCandidateRecord candidate) => new(
            candidate.ProjectId,
            candidate.PlanId,
            candidate.CandidateId,
            candidate.OwnerId,
            candidate.BaseRevisionId,
            candidate.LandRevisionId,
            candidate.RequirementsRevisionId,
            candidate.GeometryHash,
            candidate.ValidationId);

    private static string Hash(string geometry) =>
        PlanRevisionService.ComputeGeometryHash(geometry);
}
