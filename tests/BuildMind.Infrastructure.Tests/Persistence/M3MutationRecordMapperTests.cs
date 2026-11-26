using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3MutationRecordMapperTests
{
    private static readonly DateTimeOffset Now = new(
        2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(ProvisionalMutationOperation.CandidateApply)]
    [InlineData(ProvisionalMutationOperation.PlanRevisionAppend)]
    public void Prepared_revision_maps_exactly(
        ProvisionalMutationOperation operation)
    {
        var (scope, prepared) = RevisionInput(operation);
        var revisionId = Guid.NewGuid();
        var commandId = Guid.NewGuid();

        var record = operation ==
            ProvisionalMutationOperation.CandidateApply
            ? M3PlanRevisionRecordMapper.ToRecord(
                ApplyRequest(scope, prepared),
                revisionId, 2, Now,
                commandId, "Moved bedroom wall")
            : M3PlanRevisionRecordMapper.ToRecord(
                AppendRequest(scope, prepared),
                revisionId, 2, Now,
                commandId, "Moved bedroom wall");

        Assert.Equal(scope.ProjectId, record.ProjectId);
        Assert.Equal(scope.PlanId, record.PlanId);
        Assert.Equal(revisionId, record.RevisionId);
        Assert.Equal(prepared.ExpectedBaseRevisionId,
            record.ParentRevisionId);
        Assert.Equal(2, record.VersionNumber);
        Assert.Equal(prepared.Geometry.ExactJson,
            record.GeometryJson);
        Assert.Equal(prepared.Geometry.GeometryHash,
            record.GeometryHash);
        Assert.Equal(prepared.Validation.ValidationId,
            record.ValidationId);
        Assert.Equal(prepared.Validation.GeometryHash,
            record.ValidationGeometryHash);
        Assert.Equal(scope.TrustedActorId, record.CreatedBy);
        Assert.Equal(commandId, record.EditCommandId);
        Assert.Equal(Now, record.CreatedAtUtc);

        using var codes = JsonDocument.Parse(
            record.ValidationIssueCodesJson!);
        Assert.Equal("W01",
            codes.RootElement[0].GetString());
    }

    [Fact]
    public void Foreign_geometry_scope_is_rejected()
    {
        var (scope, prepared) = RevisionInput(
            ProvisionalMutationOperation.CandidateApply,
            geometryProjectId: Guid.NewGuid());

        Assert.Throws<ArgumentException>(() =>
            M3PlanRevisionRecordMapper.ToRecord(
                ApplyRequest(scope, prepared),
                Guid.NewGuid(), 2, Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Non_appended_version_is_rejected(long version)
    {
        var (scope, prepared) = RevisionInput(
            ProvisionalMutationOperation.CandidateApply);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            M3PlanRevisionRecordMapper.ToRecord(
                ApplyRequest(scope, prepared),
                Guid.NewGuid(), version, Now));
    }

    [Fact]
    public void Parent_identity_cannot_be_reused_as_revision_identity()
    {
        var (scope, prepared) = RevisionInput(
            ProvisionalMutationOperation.CandidateApply);

        Assert.Throws<ArgumentException>(() =>
            M3PlanRevisionRecordMapper.ToRecord(
                ApplyRequest(scope, prepared),
                prepared.ExpectedBaseRevisionId,
                2, Now));
    }

    [Fact]
    public void Invalid_provider_timestamp_is_rejected()
    {
        var (scope, prepared) = RevisionInput(
            ProvisionalMutationOperation.CandidateApply);

        Assert.Throws<ArgumentException>(() =>
            M3PlanRevisionRecordMapper.ToRecord(
                ApplyRequest(scope, prepared),
                Guid.NewGuid(), 2,
                Now.ToOffset(TimeSpan.FromHours(5.5))));
    }

    [Fact]
    public void Oversized_change_summary_is_rejected()
    {
        var (scope, prepared) = RevisionInput(
            ProvisionalMutationOperation.CandidateApply);

        Assert.Throws<ArgumentException>(() =>
            M3PlanRevisionRecordMapper.ToRecord(
                ApplyRequest(scope, prepared),
                Guid.NewGuid(), 2, Now,
                changeSummary: new string(
                    'x', PlanRevisionRecord.ChangeSummaryMaxLength + 1)));
    }

    [Fact]
    public void Final_confirmation_maps_exact_provider_outcomes()
    {
        var request = ConfirmationRequest();
        var confirmationId = Guid.NewGuid();

        var record = M3FinalConfirmationRecordMapper.ToRecord(
            request, confirmationId, Now);

        Assert.Equal(request.Scope.ProjectId, record.ProjectId);
        Assert.Equal(request.Scope.PlanId, record.PlanId);
        Assert.Equal(confirmationId, record.ConfirmationId);
        Assert.Equal(request.Confirmation.ExactRevisionId,
            record.ExactRevisionId);
        Assert.Equal(request.Confirmation.GeometryHash,
            record.GeometryHash);
        Assert.Equal(request.Confirmation.ValidationEvidenceId,
            record.ValidationEvidenceId);
        Assert.Equal(request.Scope.TrustedActorId,
            record.ConfirmedBy);
        Assert.True(record.WarningAcknowledged);
        Assert.Equal(Now, record.ConfirmedAtUtc);
    }

    [Fact]
    public void Confirmation_requires_provider_identity_and_utc_time()
    {
        var request = ConfirmationRequest();

        Assert.Throws<ArgumentException>(() =>
            M3FinalConfirmationRecordMapper.ToRecord(
                request, Guid.Empty, Now));
        Assert.Throws<ArgumentException>(() =>
            M3FinalConfirmationRecordMapper.ToRecord(
                request, Guid.NewGuid(), Now.AddTicks(1)));
    }

    private static (
        AtomicMutationScope Scope,
        PreparedRevisionSnapshot Prepared) RevisionInput(
        ProvisionalMutationOperation operation,
        Guid? geometryProjectId = null)
    {
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();
        var scope = AtomicMutationScope.Create(
            project, plan, Guid.NewGuid(), operation,
            actor, new AuthorizationVersion(1));

        var geometryDto = new PlanGeometryDto
        {
            SchemaVersion = GeometrySchemaInfo.DraftVersion,
            ProjectId = geometryProjectId ?? project,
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
                    Rooms = [], Walls = [], Openings = []
                }
            ]
        };
        var json = JsonSerializer.Serialize(geometryDto);
        var hash = PlanRevisionService.ComputeGeometryHash(json);
        var geometry = FrozenGeometrySnapshot.Create(
            geometryDto.SchemaVersion, json, hash);
        var validation = FrozenValidationEvidence.Create(
            Guid.NewGuid(), "validator-v1", hash,
            land, requirements, true, true, "VERIFIED", false,
            Now, ["W01"]);

        return (scope, PreparedRevisionSnapshot.Create(
            Guid.NewGuid(), land, requirements,
            geometry, validation));
    }

    private static FinalPlanConfirmationMutationRequest
        ConfirmationRequest()
    {
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        var authorization = new AuthorizationVersion(1);
        var scope = AtomicMutationScope.Create(
            project, plan, operationId,
            ProvisionalMutationOperation.FinalPlanConfirmation,
            actor, authorization);
        var confirmation = PreparedConfirmationSnapshot.Create(
            Guid.NewGuid(),
            PlanRevisionService.ComputeGeometryHash("{}"),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true);
        var input = new FinalPlanConfirmationFingerprintInput(
            new MutationFingerprintScope(
                project, plan, operationId, actor, authorization),
            confirmation.ExactRevisionId,
            confirmation.GeometryHash,
            confirmation.ValidationEvidenceId,
            confirmation.LandRevisionId,
            confirmation.RequirementsRevisionId,
            confirmation.WarningAcknowledged);
        var fingerprint = MutationFingerprintProfileV1.Compute(input);

        return FinalPlanConfirmationMutationRequest.Create(
            scope,
            new AuthorizationBinding(project, actor, authorization),
            new MutationIdentity(
                operationId,
                ProvisionalMutationOperation.FinalPlanConfirmation,
                MutationFingerprintProfileV1.ProfileNumber,
                fingerprint),
            confirmation);
    }

    private static CandidateApplyMutationRequest ApplyRequest(
        AtomicMutationScope scope,
        PreparedRevisionSnapshot prepared)
    {
        var candidateId = Guid.NewGuid();
        var fingerprintScope = new MutationFingerprintScope(
            scope.ProjectId,
            scope.PlanId,
            scope.OperationId,
            scope.TrustedActorId,
            scope.AuthorizationVersion);
        var input = new CandidateApplyFingerprintInput(
            fingerprintScope,
            candidateId,
            prepared.ExpectedBaseRevisionId,
            prepared.LandRevisionId,
            prepared.RequirementsRevisionId,
            prepared.Geometry.GeometryHash,
            prepared.Validation.ValidationId);

        return CandidateApplyMutationRequest.Create(
            scope,
            new AuthorizationBinding(
                scope.ProjectId,
                scope.TrustedActorId,
                scope.AuthorizationVersion),
            new MutationIdentity(
                scope.OperationId,
                ProvisionalMutationOperation.CandidateApply,
                MutationFingerprintProfileV1.ProfileNumber,
                MutationFingerprintProfileV1.Compute(input)),
            candidateId,
            prepared.ExpectedBaseRevisionId,
            prepared.LandRevisionId,
            prepared.RequirementsRevisionId,
            prepared.Geometry.GeometryHash,
            prepared.Validation.ValidationId,
            prepared);
    }

    private static PlanRevisionAppendMutationRequest AppendRequest(
        AtomicMutationScope scope,
        PreparedRevisionSnapshot prepared)
    {
        var fingerprintScope = new MutationFingerprintScope(
            scope.ProjectId,
            scope.PlanId,
            scope.OperationId,
            scope.TrustedActorId,
            scope.AuthorizationVersion);
        var input = new PlanRevisionAppendFingerprintInput(
            fingerprintScope,
            prepared.ExpectedBaseRevisionId,
            prepared.Geometry.GeometryHash,
            prepared.LandRevisionId,
            prepared.RequirementsRevisionId,
            prepared.Validation.ValidationId,
            prepared.Geometry.SchemaVersion);

        return PlanRevisionAppendMutationRequest.Create(
            scope,
            new AuthorizationBinding(
                scope.ProjectId,
                scope.TrustedActorId,
                scope.AuthorizationVersion),
            new MutationIdentity(
                scope.OperationId,
                ProvisionalMutationOperation.PlanRevisionAppend,
                MutationFingerprintProfileV1.ProfileNumber,
                MutationFingerprintProfileV1.Compute(input)),
            prepared);
    }
}
