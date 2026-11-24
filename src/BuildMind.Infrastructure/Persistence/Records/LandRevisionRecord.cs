namespace BuildMind.Infrastructure.Persistence.Records;

/// <summary>
/// Persistence row for a project land revision.
/// Domain entities are reconstructed through LandRevision.Rehydrate.
/// </summary>
internal sealed class LandRevisionRecord
{
    public const int VersionMaxLength = 64;
    public const int GeometryHashLength = 71;
    public const int ReportedAreaUnitMaxLength = 16;
    public const int ReviewStatusMaxLength = 32;
    public const int SourceReferenceTextMaxLength = 500;

    public Guid Id { get; set; }

    public Guid ProjectId { get; set; }

    public long RevisionNumber { get; set; }

    public string GeometrySchemaVersion { get; set; } = string.Empty;

    public string BoundaryGeometryJson { get; set; } = string.Empty;

    /// <summary>Canonical Domain representation: sha256: followed by 64 lowercase hex characters.</summary>
    public string GeometryHash { get; set; } = string.Empty;

    public double AreaM2 { get; set; }

    public double PerimeterM { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    // Survey-reported area is independent of geometry-computed area.
    public double? ReportedAreaOriginalValue { get; set; }

    public string? ReportedAreaUnit { get; set; }

    public double? ReportedAreaM2 { get; set; }

    public Guid? ReportedAreaSourceFileId { get; set; }

    public int? ReportedAreaSourcePageNumber { get; set; }

    public string? ReportedAreaSourceReferenceText { get; set; }

    public string? ReportedAreaReviewStatus { get; set; }
}
