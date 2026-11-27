using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;

namespace BuildMind.Application.UnitTests.Land;

public sealed class LandRevisionTests
{
    private const string GeometryJson =
        """{"type":"Polygon","coordinates":[[[0,0],[10,0],[10,20],[0,20],[0,0]]]}""";

    private static LandRevision CreateValid() =>
        LandRevision.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            "draft",
            GeometryJson,
            200,
            60,
            DateTimeOffset.UtcNow);

    private static LandAreaSourceReference CreateSource() =>
        new(Guid.NewGuid());

    [Fact]
    public void Create_ComputesSha256HashFromExactGeometryJson()
    {
        var revision = CreateValid();

        var bytes = Encoding.UTF8.GetBytes(GeometryJson);
        var expectedHash = "sha256:" +
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        Assert.Equal(expectedHash, revision.GeometryHash);
    }

    [Fact]
    public void Rehydrate_AcceptsMatchingGeometryHash()
    {
        var original = CreateValid();

        var restored = LandRevision.Rehydrate(
            original.Id,
            original.ProjectId,
            original.RevisionNumber,
            original.GeometrySchemaVersion,
            original.BoundaryGeometryJson,
            original.GeometryHash,
            original.AreaM2,
            original.PerimeterM,
            original.CreatedAtUtc);

        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.GeometryHash, restored.GeometryHash);
    }

    [Fact]
    public void Rehydrate_RejectsMismatchedGeometryHash()
    {
        var original = CreateValid();

        Assert.Throws<ArgumentException>(() =>
            LandRevision.Rehydrate(
                original.Id,
                original.ProjectId,
                original.RevisionNumber,
                original.GeometrySchemaVersion,
                original.BoundaryGeometryJson,
                "sha256:" + new string('0', 64),
                original.AreaM2,
                original.PerimeterM,
                original.CreatedAtUtc));
    }

    [Fact]
    public void Rehydrate_RejectsMalformedGeometryHash()
    {
        var original = CreateValid();

        Assert.Throws<ArgumentException>(() =>
            LandRevision.Rehydrate(
                original.Id,
                original.ProjectId,
                original.RevisionNumber,
                original.GeometrySchemaVersion,
                original.BoundaryGeometryJson,
                "invalid-hash",
                original.AreaM2,
                original.PerimeterM,
                original.CreatedAtUtc));
    }

    [Fact]
    public void Create_RejectsEmptyRevisionId()
    {
        Assert.Throws<ArgumentException>(() =>
            LandRevision.Create(
                Guid.Empty,
                Guid.NewGuid(),
                1,
                "draft",
                GeometryJson,
                200,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsEmptyProjectId()
    {
        Assert.Throws<ArgumentException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.Empty,
                1,
                "draft",
                GeometryJson,
                200,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsInvalidRevisionNumber()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                0,
                "draft",
                GeometryJson,
                200,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsEmptyGeometrySchemaVersion()
    {
        Assert.Throws<ArgumentException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                " ",
                GeometryJson,
                200,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsInvalidJson()
    {
        Assert.ThrowsAny<JsonException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                "draft",
                "{invalid-json}",
                200,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsWhitespaceGeometryJson()
    {
        Assert.Throws<ArgumentException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                "draft",
                " ",
                200,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsNonPositiveArea()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                "draft",
                GeometryJson,
                0,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsNonFiniteArea()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                "draft",
                GeometryJson,
                double.NaN,
                60,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsNonPositivePerimeter()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                "draft",
                GeometryJson,
                200,
                0,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsNonFinitePerimeter()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LandRevision.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                "draft",
                GeometryJson,
                200,
                double.PositiveInfinity,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_PreservesReportedAreaAndSource()
    {
        var source = new LandAreaSourceReference(
            Guid.NewGuid(), 2, "Survey plan area");

        var reported = new ReportedLandArea(
            250,
            ReportedAreaUnit.FT2,
            source,
            ReportedAreaReviewStatus.ManualReviewRequired);

        var revision = LandRevision.Create(
            Guid.NewGuid(), Guid.NewGuid(), 1, "draft",
            GeometryJson, 200, 60, DateTimeOffset.UtcNow, reported);

        Assert.Same(reported, revision.ReportedArea);
        Assert.Equal(250, revision.ReportedArea!.OriginalValue);
        Assert.Equal(source.FileId, revision.ReportedArea.Source.FileId);
    }

    [Fact]
    public void ReportedArea_UnknownUnit_DoesNotAssumeSquareMetres()
    {
        var reported = new ReportedLandArea(
            250, ReportedAreaUnit.Unknown, CreateSource());

        Assert.Equal(250, reported.OriginalValue);
        Assert.Null(reported.AreaM2);
    }

    [Fact]
    public void LandRevision_KeepsComputedAndReportedAreasSeparate()
    {
        var reported = new ReportedLandArea(
            250, ReportedAreaUnit.M2, CreateSource());

        var revision = LandRevision.Create(
            Guid.NewGuid(), Guid.NewGuid(), 1, "draft",
            GeometryJson, 200, 60, DateTimeOffset.UtcNow, reported);

        Assert.Equal(200, revision.AreaM2);
        Assert.Equal(250, revision.ReportedArea!.AreaM2);
    }

    [Fact]
    public void Create_WithoutReportedArea_RemainsSupported()
    {
        var revision = CreateValid();

        Assert.Null(revision.ReportedArea);
    }

    [Fact]
    public void ReportedArea_ConvertsSquareFeetToSquareMetres()
    {
        var reported = new ReportedLandArea(
            250, ReportedAreaUnit.FT2, CreateSource());

        Assert.Equal(23.22576, reported.AreaM2!.Value, 5);
    }

    [Fact]
    public void ReportedArea_SquareMetresRemainUnchanged()
    {
        var reported = new ReportedLandArea(
            250, ReportedAreaUnit.M2, CreateSource());

        Assert.Equal(250, reported.AreaM2);
    }

    [Fact]
    public void ReportedArea_RejectsZeroValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ReportedLandArea(
                0, ReportedAreaUnit.M2, CreateSource()));
    }

    [Fact]
    public void ReportedArea_RejectsNegativeValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ReportedLandArea(
                -10, ReportedAreaUnit.M2, CreateSource()));
    }

    [Fact]
    public void ReportedArea_RejectsNonFiniteValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ReportedLandArea(
                double.NaN, ReportedAreaUnit.M2, CreateSource()));
    }

    [Fact]
    public void ReportedArea_RejectsInfiniteValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ReportedLandArea(
                double.PositiveInfinity, ReportedAreaUnit.M2, CreateSource()));
    }

    [Fact]
    public void LandAreaSource_RejectsEmptyFileId()
    {
        Assert.Throws<ArgumentException>(() =>
            new LandAreaSourceReference(Guid.Empty));
    }

    [Fact]
    public void LandAreaSource_RejectsInvalidPageNumber()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LandAreaSourceReference(Guid.NewGuid(), 0));
    }

    [Fact]
    public void LandAreaSource_RejectsReferenceTextOver500Characters()
    {
        Assert.Throws<ArgumentException>(() =>
            new LandAreaSourceReference(
                Guid.NewGuid(),
                referenceText: new string('a', 501)));
    }

    [Fact]
    public void LandAreaSource_AcceptsReferenceTextAt500Characters()
    {
        var source = new LandAreaSourceReference(
            Guid.NewGuid(),
            referenceText: new string('a', 500));

        Assert.Equal(500, source.ReferenceText!.Length);
    }

    [Fact]
    public void ReportedArea_RejectsInvalidUnit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ReportedLandArea(
                100, (ReportedAreaUnit)999, CreateSource()));
    }

    [Fact]
    public void ReportedArea_RejectsInvalidReviewStatus()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ReportedLandArea(
                100,
                ReportedAreaUnit.M2,
                CreateSource(),
                (ReportedAreaReviewStatus)999));
    }

    [Fact]
    public void ReportedArea_RejectsNullSource()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ReportedLandArea(
                100,
                ReportedAreaUnit.M2,
                null!));
    }
}
