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
    public const int LocationLocalityIdMaxLength = 100;
    public const int LocationLocalityNameMaxLength = 200;
    public const int LocationEnumMaxLength = 32;
    public const int LocationVerificationProviderMaxLength = 100;

    public Guid Id { get; set; }

    public Guid ProjectId { get; set; }

    public long RevisionNumber { get; set; }

    public string GeometrySchemaVersion { get; set; } = string.Empty;

    public string BoundaryGeometryJson { get; set; } = string.Empty;

    /// <summary>Canonical Domain representation: sha256: followed by 64 lowercase hex characters.</summary>
    public string GeometryHash { get; set; } = string.Empty;

    public double AreaM2 { get; set; }

    public double? PerimeterM { get; set; }

    public string LandJson { get; set; } = string.Empty;

    public int EdgeCount { get; set; }

    public Guid? SurveyId { get; set; }

    public Guid? CreatedBy { get; set; }

    public string? FrameJson { get; set; }

    public string? GeometryDigest { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    // Survey-reported area is independent of geometry-computed area.
    public double? ReportedAreaOriginalValue { get; set; }

    public string? ReportedAreaUnit { get; set; }

    public double? ReportedAreaM2 { get; set; }

    public Guid? ReportedAreaSourceFileId { get; set; }

    public int? ReportedAreaSourcePageNumber { get; set; }

    public string? ReportedAreaSourceReferenceText { get; set; }

    public string? ReportedAreaReviewStatus { get; set; }

    /// <summary>How the boundary's metric scale was established (null = not stated). See LandMeasurementBasis.</summary>
    public string? MeasurementBasis { get; set; }

    // Optional survey/site location. All-null means a legacy or missing location.
    public string? LocationLocalityId { get; set; }

    public string? LocationLocalityName { get; set; }

    public double? LocationLatitude { get; set; }

    public double? LocationLongitude { get; set; }

    public string? LocationSource { get; set; }

    public string? LocationVerificationStatus { get; set; }

    public string? LocationVerificationProvider { get; set; }

    public DateTimeOffset? LocationVerifiedAtUtc { get; set; }
}
