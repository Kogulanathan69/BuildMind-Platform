using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3CandidateRecordMapperTests
{
    [Fact]
    public void Valid_candidate_maps_to_exact_pending_record()
    {
        var (request, candidate) = CreateInput();

        var record = M3CandidateRecordMapper.ToPendingRecord(
            request, candidate);

        Assert.Equal(request.Scope.ProjectId, record.ProjectId);
        Assert.Equal(request.Scope.PlanId, record.PlanId);
        Assert.Equal(candidate.CandidateId, record.CandidateId);
        Assert.Equal(candidate.OwnerId, record.OwnerId);
        Assert.Equal(candidate.BaseRevisionId, record.BaseRevisionId);
        Assert.Equal(candidate.LandRevisionId, record.LandRevisionId);
        Assert.Equal(candidate.RequirementsRevisionId, record.RequirementsRevisionId);
        Assert.Equal(request.Command.CommandId, record.CommandId);

        Assert.Equal(candidate.Geometry.ExactJson, record.GeometryJson);
        Assert.Equal(candidate.Geometry.GeometryHash, record.GeometryHash);
        Assert.Equal(candidate.Validation.ValidationId, record.ValidationId);
        Assert.Equal(candidate.Validation.GeometryHash, record.ValidationGeometryHash);
        Assert.Equal(candidate.CreatedAtUtc, record.CreatedAtUtc);
        Assert.Equal(candidate.ExpiresAtUtc, record.ExpiresAtUtc);
        Assert.Equal(CandidatePreviewStatus.Pending, record.Status);
        Assert.Null(record.AppliedRevisionId);

        using var codes = JsonDocument.Parse(record.ValidationIssueCodesJson);
        Assert.Equal(JsonValueKind.Array, codes.RootElement.ValueKind);
    }

    [Fact]
    public void Foreign_owner_is_rejected()
    {
        var (request, candidate) = CreateInput(foreignOwner: true);

        Assert.Throws<ArgumentException>(() =>
            M3CandidateRecordMapper.ToPendingRecord(request, candidate));
    }

    [Fact]
    public void Foreign_plan_geometry_is_rejected()
    {
        var (request, candidate) = CreateInput(foreignPlan: true);

        Assert.Throws<ArgumentException>(() =>
            M3CandidateRecordMapper.ToPendingRecord(request, candidate));
    }

    [Fact]
    public void Wrong_operation_cannot_construct_candidate_create_request()
    {
        Assert.Throws<ArgumentException>(() =>
            CreateInput(operationKind: ProvisionalMutationOperation.CandidateApply));
    }

    private static (
        CandidateCreateMutationRequest Request,
        PreparedCandidateSnapshot Candidate)
        CreateInput(bool foreignOwner = false, bool foreignPlan = false,
            ProvisionalMutationOperation operationKind = ProvisionalMutationOperation.CandidateCreate)
    {
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var baseRevision = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();
        var version = new AuthorizationVersion(1);

        var scope = AtomicMutationScope.Create(
            project, plan, operation,
            operationKind,
            actor, version);

        using var payload = JsonDocument.Parse(
            "{\"deltaX\":1.25,\"deltaY\":-0.5}");

        var command = new PlanEditCommandDto
        {
            CommandId = Guid.NewGuid(),
            CommandType = PlanEditCommandTypes.MoveRoom,
            FloorId = Guid.NewGuid(),
            TargetId = Guid.NewGuid(),
            Payload = payload.RootElement.Clone()
        };

        var fingerprint = MutationFingerprintProfileV1.Compute(
            new CandidateCreateFingerprintInput(
                new MutationFingerprintScope(
                    project, plan, operation, actor, version),
                baseRevision, land, requirements,
                GeometrySchemaInfo.DraftVersion, command));

        var request = CandidateCreateMutationRequest.Create(
            scope,
            new AuthorizationBinding(project, actor, version),
            new MutationIdentity(
                operation,
                ProvisionalMutationOperation.CandidateCreate,
                MutationFingerprintProfileV1.ProfileNumber,
                fingerprint),
            baseRevision, land, requirements,
            GeometrySchemaInfo.DraftVersion,
            command);

        var geometryDto = new PlanGeometryDto
        {
            SchemaVersion = GeometrySchemaInfo.DraftVersion,
            ProjectId = project,
            PlanId = foreignPlan ? Guid.NewGuid() : plan,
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
            Floors = new[]
            {
                new FloorDto
                {
                    Id = Guid.NewGuid(),
                    Level = 0,
                    Rooms = Array.Empty<RoomDto>(),
                    Walls = Array.Empty<WallDto>(),
                    Openings = Array.Empty<OpeningDto>()
                }
            }
        };

        var json = JsonSerializer.Serialize(geometryDto);

        var geometry = FrozenGeometrySnapshot.Create(
            GeometrySchemaInfo.DraftVersion,
            json,
            PlanRevisionService.ComputeGeometryHash(json));

        var now = new DateTimeOffset(
            2026, 11, 25, 6, 0, 0, TimeSpan.Zero);

        var validation = FrozenValidationEvidence.Create(
            Guid.NewGuid(), "validator-v1",
            geometry.GeometryHash,
            land, requirements,
            true, true, "VERIFIED", false, now);

        var candidate = PreparedCandidateSnapshot.Create(
            Guid.NewGuid(),
            foreignOwner ? Guid.NewGuid() : actor,
            baseRevision,
            land,
            requirements,
            geometry,
            validation,
            now,
            now.AddMinutes(15));

        return (request, candidate);
    }
}
