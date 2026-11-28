using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildMind.Domain.ValueObjects;
using BuildMind.Domain.ValueObjects.Land;

namespace BuildMind.Domain.Entities;

/// <summary>
/// Immutable snapshot of a project's land boundary.
/// Geometry structure remains schema-versioned and opaque to the Domain layer.
/// </summary>
public sealed class LandRevision
{
    public Guid Id { get; }
    public Guid ProjectId { get; }
    public long RevisionNumber { get; }
    public string GeometrySchemaVersion { get; }
    public string BoundaryGeometryJson { get; }
    public string GeometryHash { get; }
    public double AreaM2 { get; }
    public double PerimeterM { get; }
    public ReportedLandArea? ReportedArea { get; }
    public LandLocation Location { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    private LandRevision(
        Guid id,
        Guid projectId,
        long revisionNumber,
        string geometrySchemaVersion,
        string boundaryGeometryJson,
        string geometryHash,
        double areaM2,
        double perimeterM,
        DateTimeOffset createdAtUtc,
        ReportedLandArea? reportedArea,
        LandLocation? location)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Revision identity is required.", nameof(id));

        if (projectId == Guid.Empty)
            throw new ArgumentException("Project identity is required.", nameof(projectId));

        if (revisionNumber <= 0)
            throw new ArgumentOutOfRangeException(nameof(revisionNumber));

        ArgumentException.ThrowIfNullOrWhiteSpace(geometrySchemaVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(boundaryGeometryJson);

        if (!double.IsFinite(areaM2) || areaM2 <= 0)
            throw new ArgumentOutOfRangeException(nameof(areaM2));

        if (!double.IsFinite(perimeterM) || perimeterM <= 0)
            throw new ArgumentOutOfRangeException(nameof(perimeterM));

        using (JsonDocument.Parse(boundaryGeometryJson))
        {
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(geometryHash);

        var expectedHash = ComputeGeometryHash(boundaryGeometryJson);

        if (!string.Equals(geometryHash, expectedHash, StringComparison.Ordinal))
            throw new ArgumentException(
                "Geometry hash does not match the geometry snapshot.",
                nameof(geometryHash));

        Id = id;
        ProjectId = projectId;
        RevisionNumber = revisionNumber;
        GeometrySchemaVersion = geometrySchemaVersion;
        BoundaryGeometryJson = boundaryGeometryJson;
        GeometryHash = geometryHash;
        AreaM2 = areaM2;
        PerimeterM = perimeterM;
        ReportedArea = reportedArea;
        Location = location ?? LandLocation.Missing();
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
    }

    public static LandRevision Create(
        Guid id,
        Guid projectId,
        long revisionNumber,
        string geometrySchemaVersion,
        string boundaryGeometryJson,
        double areaM2,
        double perimeterM,
        DateTimeOffset createdAtUtc,
        ReportedLandArea? reportedArea = null,
        LandLocation? location = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(boundaryGeometryJson);

        return new LandRevision(
            id,
            projectId,
            revisionNumber,
            geometrySchemaVersion,
            boundaryGeometryJson,
            ComputeGeometryHash(boundaryGeometryJson),
            areaM2,
            perimeterM,
            createdAtUtc,
            reportedArea,
            location);
    }

    public static LandRevision Rehydrate(
        Guid id,
        Guid projectId,
        long revisionNumber,
        string geometrySchemaVersion,
        string boundaryGeometryJson,
        string geometryHash,
        double areaM2,
        double perimeterM,
        DateTimeOffset createdAtUtc,
        ReportedLandArea? reportedArea = null,
        LandLocation? location = null) =>
        new(
            id,
            projectId,
            revisionNumber,
            geometrySchemaVersion,
            boundaryGeometryJson,
            geometryHash,
            areaM2,
            perimeterM,
            createdAtUtc,
            reportedArea,
            location);

    private static string ComputeGeometryHash(string geometryJson)
    {
        var bytes = Encoding.UTF8.GetBytes(geometryJson);
        var hash = SHA256.HashData(bytes);

        return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant();
    }
}
