using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3CandidateApplyFoundationTests
{
    private static readonly DateTimeOffset Now = new(
        2026, 11, 27, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Exact_eligible_candidate_prepares_and_transitions()
    {
        var candidate = Candidate();
        var request = ApplyRequest(candidate);
        var revisionId = Guid.NewGuid();

        var applied = M3CandidateTerminalTransition.TryApply(
            request, candidate, revisionId, Now, out var preparation);

        Assert.True(applied);
        Assert.NotNull(preparation);
        Assert.Equal(candidate.CandidateId, preparation.SourceCandidateId);
        Assert.Equal(candidate.CommandId, preparation.EditCommandId);
        Assert.Equal(candidate.GeometryJson,
            preparation.Revision.Geometry.ExactJson);
        Assert.Equal(CandidatePreviewStatus.Applied, candidate.Status);
        Assert.Equal(revisionId, candidate.AppliedRevisionId);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void Apply_observes_exact_expiry_boundary(
        int microseconds, bool expected)
    {
        var candidate = Candidate(expiresAtUtc: Now);

        var applied = M3CandidateTerminalTransition.TryApply(
            ApplyRequest(candidate), candidate, Guid.NewGuid(),
            Now.AddTicks(microseconds * 10L), out var preparation);

        Assert.Equal(expected, applied);
        Assert.Equal(expected, preparation is not null);
        Assert.Equal(
            expected ? CandidatePreviewStatus.Applied : CandidatePreviewStatus.Pending,
            candidate.Status);
    }

    [Theory]
    [InlineData(CandidatePreviewStatus.Applied)]
    [InlineData(CandidatePreviewStatus.Rejected)]
    [InlineData(CandidatePreviewStatus.Expired)]
    public void Terminal_candidate_cannot_be_applied(
        CandidatePreviewStatus status)
    {
        var existingRevision = status == CandidatePreviewStatus.Applied
            ? Guid.NewGuid()
            : (Guid?)null;
        var candidate = Candidate(status: status,
            appliedRevisionId: existingRevision);

        Assert.False(M3CandidateTerminalTransition.TryApply(
            ApplyRequest(candidate), candidate, Guid.NewGuid(), Now,
            out var preparation));
        Assert.Null(preparation);
        Assert.Equal(status, candidate.Status);
        Assert.Equal(existingRevision, candidate.AppliedRevisionId);
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("candidate")]
    [InlineData("base")]
    [InlineData("validation")]
    public void Request_binding_mismatch_does_not_transition(string field)
    {
        var candidate = Candidate();
        var request = ApplyRequest(candidate, mismatch: field);

        Assert.False(M3CandidateTerminalTransition.TryApply(
            request, candidate, Guid.NewGuid(), Now, out var preparation));
        Assert.Null(preparation);
        Assert.Equal(CandidatePreviewStatus.Pending, candidate.Status);
        Assert.Null(candidate.AppliedRevisionId);
    }

    [Fact]
    public void Request_cannot_substitute_frozen_validation_metadata()
    {
        var candidate = Candidate();
        var request = ApplyRequest(candidate,
            validatorVersion: "substituted-validator");

        Assert.False(M3CandidateTerminalTransition.TryApply(
            request, candidate, Guid.NewGuid(), Now, out var preparation));
        Assert.Null(preparation);
        Assert.Equal(CandidatePreviewStatus.Pending, candidate.Status);
    }

    [Fact]
    public void Blocking_persisted_validation_fails_closed()
    {
        var candidate = Candidate(hasBlockingIssues: true);

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateTerminalTransition.TryApply(
                ApplyRequest(candidate, hasBlockingIssues: false),
                candidate, Guid.NewGuid(), Now, out _));
        Assert.Equal(CandidatePreviewStatus.Pending, candidate.Status);
    }

    [Fact]
    public void Revision_identity_must_be_provider_created_and_not_the_parent()
    {
        var candidate = Candidate();
        var request = ApplyRequest(candidate);

        Assert.Throws<ArgumentException>(() =>
            M3CandidateTerminalTransition.TryApply(
                request, candidate, Guid.Empty, Now, out _));
        Assert.Throws<ArgumentException>(() =>
            M3CandidateTerminalTransition.TryApply(
                request, candidate, candidate.BaseRevisionId, Now, out _));
        Assert.Equal(CandidatePreviewStatus.Pending, candidate.Status);
    }

    [Fact]
    public void Successful_transition_is_single_use()
    {
        var candidate = Candidate();
        var request = ApplyRequest(candidate);
        var revisionId = Guid.NewGuid();

        Assert.True(M3CandidateTerminalTransition.TryApply(
            request, candidate, revisionId, Now, out _));
        Assert.False(M3CandidateTerminalTransition.TryApply(
            request, candidate, Guid.NewGuid(), Now, out var second));
        Assert.Null(second);
        Assert.Equal(revisionId, candidate.AppliedRevisionId);
    }

    [Fact]
    public void Receipt_round_trip_preserves_candidate_revision_and_identity()
    {
        var candidateRecord = Candidate();
        var request = ApplyRequest(candidateRecord);
        var revisionId = Guid.NewGuid();
        var candidate = AtomicCandidatePayload.Create(
            candidateRecord.CandidateId,
            candidateRecord.ProjectId,
            candidateRecord.PlanId,
            CandidatePreviewStatus.Applied,
            candidateRecord.GeometryHash,
            candidateRecord.ValidationId);
        var revision = AtomicPlanRevisionPayload.Create(
            revisionId,
            candidateRecord.ProjectId,
            candidateRecord.PlanId,
            request.PreparedRevision.Geometry,
            candidateRecord.ValidationId,
            candidateRecord.LandRevisionId,
            candidateRecord.RequirementsRevisionId);

        var receipt = M3CandidateApplyReceiptCodec.Create(
            request, candidate, revision, Now);
        var result = M3CandidateApplyReceiptCodec.Read(receipt, request);

        Assert.Equal(AtomicReceiptOperation.CandidateApply, receipt.Operation);
        Assert.Equal(revisionId, receipt.DurableOutcomeId);
        Assert.Equal(candidateRecord.CandidateId, result.Candidate.CandidateId);
        Assert.Equal(revisionId, result.Revision.RevisionId);
        Assert.Equal(candidateRecord.GeometryJson,
            result.Revision.Geometry.ExactJson);
    }

    [Fact]
    public void Receipt_conflicting_fingerprint_is_rejected()
    {
        var candidateRecord = Candidate();
        var request = ApplyRequest(candidateRecord);
        var revisionId = Guid.NewGuid();
        var candidate = AtomicCandidatePayload.Create(
            candidateRecord.CandidateId, candidateRecord.ProjectId,
            candidateRecord.PlanId, CandidatePreviewStatus.Applied,
            candidateRecord.GeometryHash, candidateRecord.ValidationId);
        var revision = AtomicPlanRevisionPayload.Create(
            revisionId, candidateRecord.ProjectId, candidateRecord.PlanId,
            request.PreparedRevision.Geometry, candidateRecord.ValidationId,
            candidateRecord.LandRevisionId,
            candidateRecord.RequirementsRevisionId);
        var receipt = M3CandidateApplyReceiptCodec.Create(
            request, candidate, revision, Now);
        var conflict = ApplyRequest(candidateRecord,
            operationId: request.Scope.OperationId,
            candidateId: Guid.NewGuid());

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateApplyReceiptCodec.Read(receipt, conflict));
    }

    [Fact]
    public void Corrupt_receipt_payload_is_rejected()
    {
        var candidateRecord = Candidate();
        var request = ApplyRequest(candidateRecord);
        var revisionId = Guid.NewGuid();
        var candidate = AtomicCandidatePayload.Create(
            candidateRecord.CandidateId, candidateRecord.ProjectId,
            candidateRecord.PlanId, CandidatePreviewStatus.Applied,
            candidateRecord.GeometryHash, candidateRecord.ValidationId);
        var revision = AtomicPlanRevisionPayload.Create(
            revisionId, candidateRecord.ProjectId, candidateRecord.PlanId,
            request.PreparedRevision.Geometry, candidateRecord.ValidationId,
            candidateRecord.LandRevisionId,
            candidateRecord.RequirementsRevisionId);
        var original = M3CandidateApplyReceiptCodec.Create(
            request, candidate, revision, Now);
        var corrupt = CopyReceipt(original,
            original.OutcomePayloadJson.Replace(
                revisionId.ToString(), Guid.NewGuid().ToString(),
                StringComparison.Ordinal));

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateApplyReceiptCodec.Read(corrupt, request));
    }

    private static AtomicMutationReceiptRecord CopyReceipt(
        AtomicMutationReceiptRecord source,
        string payload) => new()
    {
        ProjectId = source.ProjectId,
        PlanId = source.PlanId,
        OperationId = source.OperationId,
        Operation = source.Operation,
        FingerprintProfileVersion = source.FingerprintProfileVersion,
        Fingerprint = source.Fingerprint,
        AuthenticatedActorId = source.AuthenticatedActorId,
        AuthorizationVersion = source.AuthorizationVersion,
        DurableOutcomeId = source.DurableOutcomeId,
        OutcomePayloadVersion = source.OutcomePayloadVersion,
        OutcomePayloadJson = payload,
        RecordedAtUtc = source.RecordedAtUtc,
    };

    private static CandidateApplyMutationRequest ApplyRequest(
        PlanEditCandidateRecord candidate,
        string? mismatch = null,
        string? validatorVersion = null,
        bool? hasBlockingIssues = null,
        Guid? operationId = null,
        Guid? candidateId = null)
    {
        var actor = mismatch == "actor" ? Guid.NewGuid() : candidate.OwnerId;
        var scope = AtomicMutationScope.Create(
            candidate.ProjectId,
            candidate.PlanId,
            operationId ?? Guid.NewGuid(),
            ProvisionalMutationOperation.CandidateApply,
            actor,
            new AuthorizationVersion(7));
        var requestedCandidateId = candidateId ??
            (mismatch == "candidate" ? Guid.NewGuid() : candidate.CandidateId);
        var baseRevision = mismatch == "base"
            ? Guid.NewGuid() : candidate.BaseRevisionId;
        var landRevision = mismatch == "land"
            ? Guid.NewGuid() : candidate.LandRevisionId;
        var requirementsRevision = mismatch == "requirements"
            ? Guid.NewGuid() : candidate.RequirementsRevisionId;
        var validationId = mismatch == "validation"
            ? Guid.NewGuid() : candidate.ValidationId;

        var geometry = FrozenGeometrySnapshot.Create(
            candidate.GeometrySchemaVersion,
            candidate.GeometryJson,
            candidate.GeometryHash);
        var validation = FrozenValidationEvidence.Create(
            validationId,
            validatorVersion ?? candidate.ValidatorVersion,
            candidate.ValidationGeometryHash,
            landRevision,
            requirementsRevision,
            candidate.GeometryValid,
            candidate.RequirementsMatch,
            candidate.RegulatoryEvidenceStatus,
            hasBlockingIssues ?? candidate.HasBlockingIssues,
            candidate.ValidatedAtUtc,
            JsonSerializer.Deserialize<string[]>(
                candidate.ValidationIssueCodesJson)!);
        var prepared = PreparedRevisionSnapshot.Create(
            baseRevision,
            landRevision,
            requirementsRevision,
            geometry,
            validation);
        var fingerprint = MutationFingerprintProfileV1.Compute(
            new CandidateApplyFingerprintInput(
                new MutationFingerprintScope(
                    scope.ProjectId, scope.PlanId, scope.OperationId,
                    scope.TrustedActorId, scope.AuthorizationVersion),
                requestedCandidateId,
                baseRevision,
                landRevision,
                requirementsRevision,
                candidate.GeometryHash,
                validationId));

        return CandidateApplyMutationRequest.Create(
            scope,
            new AuthorizationBinding(
                scope.ProjectId, scope.TrustedActorId,
                scope.AuthorizationVersion),
            new MutationIdentity(
                scope.OperationId, scope.Operation,
                MutationFingerprintProfileV1.ProfileNumber,
                fingerprint),
            requestedCandidateId,
            baseRevision,
            landRevision,
            requirementsRevision,
            candidate.GeometryHash,
            validationId,
            prepared);
    }

    private static PlanEditCandidateRecord Candidate(
        CandidatePreviewStatus status = CandidatePreviewStatus.Pending,
        DateTimeOffset? expiresAtUtc = null,
        Guid? appliedRevisionId = null,
        bool hasBlockingIssues = false)
    {
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();
        var geometry = new PlanGeometryDto
        {
            SchemaVersion = GeometrySchemaInfo.DraftVersion,
            ProjectId = project,
            PlanId = plan,
            LandRevisionId = land,
            RequirementsRevisionId = requirements,
            CoordinateSystem = new CoordinateSystemDto
            {
                Type = "localCartesian",
                Unit = "m",
                Origin = new CoordinatePointDto { X = 0, Y = 0 },
                XDirection = "right",
                YDirection = "up"
            },
            Floors =
            [
                new FloorDto
                {
                    Id = Guid.NewGuid(),
                    Level = 0,
                    Rooms = [],
                    Walls = [],
                    Openings = []
                }
            ]
        };
        var exactJson = JsonSerializer.Serialize(geometry);
        var hash = PlanRevisionService.ComputeGeometryHash(exactJson);

        return new PlanEditCandidateRecord
        {
            ProjectId = project,
            PlanId = plan,
            CandidateId = Guid.NewGuid(),
            OwnerId = Guid.NewGuid(),
            BaseRevisionId = Guid.NewGuid(),
            LandRevisionId = land,
            RequirementsRevisionId = requirements,
            CommandId = Guid.NewGuid(),
            GeometryJson = exactJson,
            GeometryHash = hash,
            GeometrySchemaVersion = geometry.SchemaVersion,
            ValidationId = Guid.NewGuid(),
            ValidatorVersion = "validator-v1",
            ValidationGeometryHash = hash,
            GeometryValid = true,
            RequirementsMatch = true,
            RegulatoryEvidenceStatus = "VERIFIED",
            HasBlockingIssues = hasBlockingIssues,
            ValidationIssueCodesJson = "[]",
            ValidatedAtUtc = Now.AddMinutes(-2),
            CreatedAtUtc = Now.AddMinutes(-1),
            ExpiresAtUtc = expiresAtUtc ?? Now.AddMinutes(14),
            Status = status,
            AppliedRevisionId = appliedRevisionId,
        };
    }
}
