using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;

namespace BuildMind.Infrastructure.Tests.Persistence.Land;

public sealed class LandRevisionMapperTests
{
    private static readonly Guid RevisionId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid ProjectId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid SourceFileId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly DateTimeOffset CreatedAt =
        new(2026, 11, 24, 12, 30, 0, TimeSpan.FromHours(5.5));

    private const string GeometryJson =
        "{\"type\":\"Polygon\",\"coordinates\":[]}";

    private static LandRevision SampleRevision(
        ReportedLandArea? reportedArea = null,
        string schemaVersion = "land-geometry-v1")
    {
        return LandRevision.Create(
            RevisionId,
            ProjectId,
            1,
            schemaVersion,
            GeometryJson,
            120.5,
            44.2,
            CreatedAt,
            reportedArea);
    }

    private static ReportedLandArea SampleReportedArea(
        ReportedAreaUnit unit = ReportedAreaUnit.M2)
    {
        return new ReportedLandArea(
            1200,
            unit,
            new LandAreaSourceReference(
                SourceFileId,
                2,
                "Survey plan page 2"),
            ReportedAreaReviewStatus.ManualReviewRequired);
    }

    [Fact]
    public void Core_land_revision_fields_round_trip()
    {
        var original = SampleRevision();

        var record = LandRevisionMapper.ToRecord(original);
        var restored = LandRevisionMapper.ToDomain(record);

        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.ProjectId, restored.ProjectId);
        Assert.Equal(original.RevisionNumber, restored.RevisionNumber);
        Assert.Equal(original.GeometrySchemaVersion, restored.GeometrySchemaVersion);
        Assert.Equal(original.BoundaryGeometryJson, restored.BoundaryGeometryJson);
        Assert.Equal(original.GeometryHash, restored.GeometryHash);
        Assert.Equal(original.AreaM2, restored.AreaM2);
        Assert.Equal(original.PerimeterM, restored.PerimeterM);
        Assert.Null(restored.ReportedArea);
    }

    [Fact]
    public void Reported_area_fields_round_trip()
    {
        var original = SampleRevision(SampleReportedArea());

        var restored = LandRevisionMapper.ToDomain(
            LandRevisionMapper.ToRecord(original));

        Assert.NotNull(restored.ReportedArea);
        Assert.Equal(1200, restored.ReportedArea.OriginalValue);
        Assert.Equal(ReportedAreaUnit.M2, restored.ReportedArea.Unit);
        Assert.Equal(1200, restored.ReportedArea.AreaM2);
        Assert.Equal(SourceFileId, restored.ReportedArea.Source.FileId);
        Assert.Equal(2, restored.ReportedArea.Source.PageNumber);
        Assert.Equal("Survey plan page 2", restored.ReportedArea.Source.ReferenceText);
        Assert.Equal(
            ReportedAreaReviewStatus.ManualReviewRequired,
            restored.ReportedArea.ReviewStatus);
    }

    [Fact]
    public void Unknown_reported_area_round_trips_with_null_converted_area()
    {
        var original = SampleRevision(
            SampleReportedArea(ReportedAreaUnit.Unknown));

        var record = LandRevisionMapper.ToRecord(original);

        Assert.Null(record.ReportedAreaM2);

        var restored = LandRevisionMapper.ToDomain(record);

        Assert.NotNull(restored.ReportedArea);
        Assert.Equal(ReportedAreaUnit.Unknown, restored.ReportedArea.Unit);
        Assert.Null(restored.ReportedArea.AreaM2);
    }

    [Fact]
    public void Square_feet_reported_area_preserves_converted_area()
    {
        var original = SampleRevision(
            SampleReportedArea(ReportedAreaUnit.FT2));

        var restored = LandRevisionMapper.ToDomain(
            LandRevisionMapper.ToRecord(original));

        Assert.Equal(
            1200 * 0.09290304,
            restored.ReportedArea!.AreaM2);
    }

    [Fact]
    public void Record_keeps_the_utc_instant()
    {
        var record = LandRevisionMapper.ToRecord(SampleRevision());

        Assert.Equal(TimeSpan.Zero, record.CreatedAtUtc.Offset);
        Assert.Equal(CreatedAt.UtcTicks, record.CreatedAtUtc.UtcTicks);
    }

    [Fact]
    public void Stored_geometry_hash_mismatch_is_reported_as_corrupt()
    {
        var record = LandRevisionMapper.ToRecord(SampleRevision());
        record.GeometryHash = "sha256:" + new string('0', 64);

        var exception = Assert.Throws<InvalidDataException>(
            () => LandRevisionMapper.ToDomain(record));

        Assert.Equal(
            "A stored land revision violates the domain contract.",
            exception.Message);
    }

    [Fact]
    public void Invalid_stored_geometry_is_reported_without_echo()
    {
        var record = LandRevisionMapper.ToRecord(SampleRevision());
        record.BoundaryGeometryJson = "not json SYNTHETIC-SECRET-7f3a9c41";

        var exception = Assert.Throws<InvalidDataException>(
            () => LandRevisionMapper.ToDomain(record));

        Assert.DoesNotContain(
            "SYNTHETIC-SECRET",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Inconsistent_reported_area_conversion_is_rejected()
    {
        var record = LandRevisionMapper.ToRecord(
            SampleRevision(SampleReportedArea()));

        record.ReportedAreaM2 = 999;

        Assert.Throws<InvalidDataException>(
            () => LandRevisionMapper.ToDomain(record));
    }

    [Fact]
    public void Unknown_unit_with_converted_area_is_rejected()
    {
        var record = LandRevisionMapper.ToRecord(
            SampleRevision(SampleReportedArea(ReportedAreaUnit.Unknown)));

        record.ReportedAreaM2 = 10;

        Assert.Throws<InvalidDataException>(
            () => LandRevisionMapper.ToDomain(record));
    }

    [Fact]
    public void Invalid_stored_identity_is_rejected()
    {
        var record = LandRevisionMapper.ToRecord(SampleRevision());
        record.ProjectId = Guid.Empty;

        Assert.Throws<InvalidDataException>(
            () => LandRevisionMapper.ToDomain(record));
    }

    [Fact]
    public void Geometry_schema_version_longer_than_column_is_rejected()
    {
        var revision = SampleRevision(
            schemaVersion: new string('v', 65));

        var exception = Assert.Throws<ArgumentException>(
            () => LandRevisionMapper.ToRecord(revision));

        Assert.DoesNotContain(
            new string('v', 65),
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Version_column_has_an_explicit_storage_limit()
    {
        Assert.Equal(64, LandRevisionRecord.VersionMaxLength);
    }

    [Fact]
    public void Numeric_reported_area_unit_is_rejected()
    {
        var record = LandRevisionMapper.ToRecord(
            SampleRevision(SampleReportedArea()));

        record.ReportedAreaUnit = "1";

        Assert.Throws<InvalidDataException>(
            () => LandRevisionMapper.ToDomain(record));
    }

    [Fact]
    public void Numeric_reported_area_review_status_is_rejected()
    {
        var record = LandRevisionMapper.ToRecord(
            SampleRevision(SampleReportedArea()));

        record.ReportedAreaReviewStatus = "1";

        Assert.Throws<InvalidDataException>(
            () => LandRevisionMapper.ToDomain(record));
    }
}