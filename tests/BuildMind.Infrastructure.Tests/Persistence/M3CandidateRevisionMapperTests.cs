using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3CandidateRevisionMapperTests
{
    [Fact]
    public void Persisted_candidate_maps_to_exact_prepared_revision()
    {
        var candidate = Candidate();

        var result = M3CandidateRevisionMapper.ToPreparedRevision(candidate);

        Assert.Equal(candidate.BaseRevisionId,
            result.ExpectedBaseRevisionId);
        Assert.Equal(candidate.LandRevisionId, result.LandRevisionId);
        Assert.Equal(candidate.RequirementsRevisionId,
            result.RequirementsRevisionId);
        Assert.Equal(candidate.ProjectId, result.Geometry.ProjectId);
        Assert.Equal(candidate.PlanId, result.Geometry.PlanId);
        Assert.Equal(candidate.GeometryJson, result.Geometry.ExactJson);
        Assert.Equal(candidate.GeometryHash, result.Geometry.GeometryHash);
        Assert.Equal(candidate.ValidationId,
            result.Validation.ValidationId);
        Assert.Equal(candidate.ValidationGeometryHash,
            result.Validation.GeometryHash);
        Assert.Equal(new[] { "W01", "W02" },
            result.Validation.IssueCodes);
    }

    [Fact]
    public void Geometry_scope_mismatch_is_rejected()
    {
        var candidate = Candidate(jsonProjectId: Guid.NewGuid());

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRevisionMapper.ToPreparedRevision(candidate));
    }

    [Fact]
    public void Tampered_geometry_bytes_are_rejected()
    {
        var candidate = Candidate(
            overrideGeometryJson: "{\"tampered\":true}");

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRevisionMapper.ToPreparedRevision(candidate));
    }

    [Fact]
    public void Validation_hash_mismatch_is_rejected()
    {
        var candidate = Candidate(
            overrideValidationHash:
                PlanRevisionService.ComputeGeometryHash("{}"));

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRevisionMapper.ToPreparedRevision(candidate));
    }

    [Fact]
    public void Blocking_validation_is_rejected()
    {
        var candidate = Candidate(hasBlockingIssues: true);

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRevisionMapper.ToPreparedRevision(candidate));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("not-json")]
    public void Invalid_issue_codes_are_rejected(string issueCodesJson)
    {
        var candidate = Candidate(issueCodesJson: issueCodesJson);

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRevisionMapper.ToPreparedRevision(candidate));
    }

    private static PlanEditCandidateRecord Candidate(
        Guid? jsonProjectId = null,
        string? overrideGeometryJson = null,
        string? overrideValidationHash = null,
        bool hasBlockingIssues = false,
        string issueCodesJson = "[\"W01\",\"W02\"]")
    {
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();
        var geometry = new PlanGeometryDto
        {
            SchemaVersion = GeometrySchemaInfo.DraftVersion,
            ProjectId = jsonProjectId ?? project,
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
        var now = new DateTimeOffset(
            2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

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
            GeometryJson = overrideGeometryJson ?? exactJson,
            GeometryHash = hash,
            GeometrySchemaVersion = geometry.SchemaVersion,
            ValidationId = Guid.NewGuid(),
            ValidatorVersion = "validator-v1",
            ValidationGeometryHash = overrideValidationHash ?? hash,
            GeometryValid = true,
            RequirementsMatch = true,
            RegulatoryEvidenceStatus = "VERIFIED",
            HasBlockingIssues = hasBlockingIssues,
            ValidationIssueCodesJson = issueCodesJson,
            ValidatedAtUtc = now,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(15),
            Status = CandidatePreviewStatus.Pending
        };
    }
}
