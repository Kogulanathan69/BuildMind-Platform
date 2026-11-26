using BuildMind.Application.Features.PlanEditor.Integration;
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

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void TerminalTransition_Reject_respects_expiry(
        int microseconds, bool expected)
    {
        var candidate = Candidate(expiresAtUtc: Now);
        var request = RejectRequest(candidate);

        var result = M3CandidateTerminalTransition.TryReject(
            request, candidate,
            Now.AddTicks(microseconds * 10L));

        Assert.Equal(expected, result);
        Assert.Equal(
            expected ? CandidatePreviewStatus.Rejected
                : CandidatePreviewStatus.Pending,
            candidate.Status);

        Assert.Null(candidate.AppliedRevisionId);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void TerminalTransition_Expire_respects_boundary(
        int microseconds, bool expected)
    {
        var candidate = Candidate(expiresAtUtc: Now);
        var request = ExpireRequest(candidate);

        var result = M3CandidateTerminalTransition.TryExpire(
            request, candidate,
            Now.AddTicks(microseconds * 10L));

        Assert.Equal(expected, result);
        Assert.Equal(
            expected ? CandidatePreviewStatus.Expired
                : CandidatePreviewStatus.Pending,
            candidate.Status);

        Assert.Null(candidate.AppliedRevisionId);
    }

    [Theory]
    [InlineData("project", false)]
    [InlineData("plan", false)]
    [InlineData("candidate", false)]
    [InlineData("owner", false)]
    [InlineData("project", true)]
    [InlineData("plan", true)]
    [InlineData("candidate", true)]
    [InlineData("owner", true)]
    public void TerminalTransition_Foreign_scope_is_denied(
        string field, bool expire)
    {
        var candidate = Candidate(
            expiresAtUtc: expire ? Now : Now.AddMinutes(1));

        var result = expire
            ? M3CandidateTerminalTransition.TryExpire(
                ExpireRequest(candidate, field),
                candidate, Now)
            : M3CandidateTerminalTransition.TryReject(
                RejectRequest(candidate, field),
                candidate, Now);

        Assert.False(result);
        Assert.Equal(CandidatePreviewStatus.Pending,
            candidate.Status);
        Assert.Null(candidate.AppliedRevisionId);
    }

    [Theory]
    [InlineData(CandidatePreviewStatus.Applied, false)]
    [InlineData(CandidatePreviewStatus.Rejected, false)]
    [InlineData(CandidatePreviewStatus.Expired, false)]
    [InlineData(CandidatePreviewStatus.Applied, true)]
    [InlineData(CandidatePreviewStatus.Rejected, true)]
    [InlineData(CandidatePreviewStatus.Expired, true)]
    public void TerminalTransition_Terminal_state_is_unchanged(
        CandidatePreviewStatus status, bool expire)
    {
        var revision = status == CandidatePreviewStatus.Applied
            ? Guid.NewGuid()
            : (Guid?)null;

        var candidate = Candidate(
            status: status,
            expiresAtUtc: expire ? Now : Now.AddMinutes(1),
            appliedRevisionId: revision);

        var result = expire
            ? M3CandidateTerminalTransition.TryExpire(
                ExpireRequest(candidate), candidate, Now)
            : M3CandidateTerminalTransition.TryReject(
                RejectRequest(candidate), candidate, Now);

        Assert.False(result);
        Assert.Equal(status, candidate.Status);
        Assert.Equal(revision, candidate.AppliedRevisionId);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void TerminalTransition_Expiry_binding_must_match(
        int microseconds)
    {
        var candidate = Candidate(expiresAtUtc: Now);

        var request = ExpireRequest(candidate,
            expiry: Now.AddTicks(microseconds * 10L));

        Assert.False(
            M3CandidateTerminalTransition.TryExpire(
                request, candidate, Now));

        Assert.Equal(CandidatePreviewStatus.Pending,
            candidate.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TerminalTransition_Tampered_geometry_fails_closed(
        bool expire)
    {
        var candidate = Candidate(
            expiresAtUtc: expire ? Now : Now.AddMinutes(1),
            persistedGeometryJson: "{\"tampered\":true}");

        Assert.Throws<InvalidDataException>(() =>
        {
            if (expire)
                M3CandidateTerminalTransition.TryExpire(
                    ExpireRequest(candidate), candidate, Now);
            else
                M3CandidateTerminalTransition.TryReject(
                    RejectRequest(candidate), candidate, Now);
        });

        Assert.Equal(CandidatePreviewStatus.Pending,
            candidate.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TerminalTransition_Second_transition_is_denied(
        bool expire)
    {
        var candidate = Candidate(
            expiresAtUtc: expire ? Now : Now.AddMinutes(1));

        if (expire)
        {
            var request = ExpireRequest(candidate);

            Assert.True(M3CandidateTerminalTransition.TryExpire(
                request, candidate, Now));

            Assert.False(M3CandidateTerminalTransition.TryExpire(
                request, candidate, Now));

            Assert.Equal(CandidatePreviewStatus.Expired,
                candidate.Status);
        }
        else
        {
            var request = RejectRequest(candidate);

            Assert.True(M3CandidateTerminalTransition.TryReject(
                request, candidate, Now));

            Assert.False(M3CandidateTerminalTransition.TryReject(
                request, candidate, Now));

            Assert.Equal(CandidatePreviewStatus.Rejected,
                candidate.Status);
        }
    }

    private static AtomicMutationScope TerminalScope(
        PlanEditCandidateRecord candidate,
        ProvisionalMutationOperation operation,
        string? mismatch)
    {
        return AtomicMutationScope.Create(
            mismatch == "project"
                ? Guid.NewGuid() : candidate.ProjectId,
            mismatch == "plan"
                ? Guid.NewGuid() : candidate.PlanId,
            Guid.NewGuid(),
            operation,
            mismatch == "owner"
                ? Guid.NewGuid() : candidate.OwnerId,
            new AuthorizationVersion(1));
    }

    private static MutationFingerprintScope FingerprintScope(
        AtomicMutationScope scope) => new(
            scope.ProjectId,
            scope.PlanId,
            scope.OperationId,
            scope.TrustedActorId,
            scope.AuthorizationVersion);

    private static AuthorizationBinding TerminalAuthorization(
        AtomicMutationScope scope) => new(
            scope.ProjectId,
            scope.TrustedActorId,
            scope.AuthorizationVersion);

    private static CandidateRejectMutationRequest RejectRequest(
        PlanEditCandidateRecord candidate,
        string? mismatch = null)
    {
        var scope = TerminalScope(candidate,
            ProvisionalMutationOperation.CandidateReject,
            mismatch);

        var candidateId = mismatch == "candidate"
            ? Guid.NewGuid() : candidate.CandidateId;

        var fingerprint = MutationFingerprintProfileV1.Compute(
            new CandidateRejectFingerprintInput(
                FingerprintScope(scope), candidateId));

        var mutation = new MutationIdentity(
            scope.OperationId, scope.Operation,
            MutationFingerprintProfileV1.ProfileNumber,
            fingerprint);

        return CandidateRejectMutationRequest.Create(
            scope, TerminalAuthorization(scope),
            mutation, candidateId);
    }

    private static CandidateExpireMutationRequest ExpireRequest(
        PlanEditCandidateRecord candidate,
        string? mismatch = null,
        DateTimeOffset? expiry = null)
    {
        var scope = TerminalScope(candidate,
            ProvisionalMutationOperation.CandidateExpire,
            mismatch);

        var candidateId = mismatch == "candidate"
            ? Guid.NewGuid() : candidate.CandidateId;

        var expiresAt = expiry ?? candidate.ExpiresAtUtc;

        var fingerprint = MutationFingerprintProfileV1.Compute(
            new CandidateExpireFingerprintInput(
                FingerprintScope(scope),
                candidateId, expiresAt));

        var mutation = new MutationIdentity(
            scope.OperationId, scope.Operation,
            MutationFingerprintProfileV1.ProfileNumber,
            fingerprint);

        return CandidateExpireMutationRequest.Create(
            scope, TerminalAuthorization(scope),
            mutation, candidateId, expiresAt);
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
