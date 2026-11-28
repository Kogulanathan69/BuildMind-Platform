
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Domain.ValueObjects.Land;
using BuildMind.Infrastructure.Persistence.Records;

namespace BuildMind.Infrastructure.Persistence.Mapping;

/// <summary>
/// Explicit mapping between LandRevision and its persistence record.
/// Domain reconstruction rechecks geometry hashes and all domain invariants.
/// </summary>
internal static class LandRevisionMapper
{
    public static LandRevisionRecord ToRecord(LandRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);

        if (revision.GeometrySchemaVersion.Length > LandRevisionRecord.VersionMaxLength)
        {
            throw new ArgumentException(
                $"Geometry schema versions are limited to {LandRevisionRecord.VersionMaxLength} characters.",
                nameof(revision));
        }

        var record = new LandRevisionRecord
        {
            Id = revision.Id,
            ProjectId = revision.ProjectId,
            RevisionNumber = revision.RevisionNumber,
            GeometrySchemaVersion = revision.GeometrySchemaVersion,
            BoundaryGeometryJson = revision.BoundaryGeometryJson,
            GeometryHash = revision.GeometryHash,
            AreaM2 = revision.AreaM2,
            PerimeterM = revision.PerimeterM,
            LandJson = revision.BoundaryGeometryJson,
            EdgeCount = 3,
            CreatedAtUtc = revision.CreatedAtUtc
        };

        if (revision.Location.State == LandLocationState.Provided)
        {
            record.LocationLocalityId = revision.Location.LocalityId;
            record.LocationLocalityName = revision.Location.LocalityName;
            record.LocationLatitude = revision.Location.Latitude;
            record.LocationLongitude = revision.Location.Longitude;
            record.LocationSource = revision.Location.Source.ToString();
            record.LocationVerificationStatus =
                revision.Location.VerificationStatus.ToString();
            record.LocationVerificationProvider =
                revision.Location.VerificationProvider;
            record.LocationVerifiedAtUtc = revision.Location.VerifiedAtUtc;
        }

        if (revision.ReportedArea is { } reported)
        {
            record.ReportedAreaOriginalValue = reported.OriginalValue;
            record.ReportedAreaUnit = reported.Unit.ToString();
            record.ReportedAreaM2 = reported.AreaM2;
            record.ReportedAreaSourceFileId = reported.Source.FileId;
            record.ReportedAreaSourcePageNumber = reported.Source.PageNumber;
            record.ReportedAreaSourceReferenceText = reported.Source.ReferenceText;
            record.ReportedAreaReviewStatus = reported.ReviewStatus.ToString();
        }

        return record;
    }

    public static LandRevision ToDomain(LandRevisionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        try
        {
            var reportedArea = RestoreReportedArea(record);
            var location = RestoreLocation(record);

            return LandRevision.Rehydrate(
                record.Id,
                record.ProjectId,
                record.RevisionNumber,
                record.GeometrySchemaVersion,
                record.BoundaryGeometryJson,
                record.GeometryHash,
                record.AreaM2,
                record.PerimeterM ?? throw new InvalidDataException("Stored land revision perimeter is missing."),
                record.CreatedAtUtc,
                reportedArea,
                location);
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or System.Text.Json.JsonException
                or InvalidDataException)
        {
            // Never expose stored geometry or survey data in the exception message.
            throw new InvalidDataException(
                "A stored land revision violates the domain contract.",
                exception);
        }
    }

    private static LandLocation RestoreLocation(LandRevisionRecord record)
    {
        var hasAnyLocationValue =
            record.LocationLocalityId is not null
            || record.LocationLocalityName is not null
            || record.LocationLatitude.HasValue
            || record.LocationLongitude.HasValue
            || record.LocationSource is not null
            || record.LocationVerificationStatus is not null
            || record.LocationVerificationProvider is not null
            || record.LocationVerifiedAtUtc.HasValue;

        if (!hasAnyLocationValue)
        {
            return LandLocation.Missing();
        }

        if (string.IsNullOrWhiteSpace(record.LocationLocalityName)
            || string.IsNullOrWhiteSpace(record.LocationSource)
            || string.IsNullOrWhiteSpace(record.LocationVerificationStatus))
        {
            throw new InvalidDataException(
                "Stored land-location fields are incomplete.");
        }

        if (!Enum.GetNames<LandLocationSource>()
                .Contains(record.LocationSource, StringComparer.Ordinal)
            || !Enum.TryParse<LandLocationSource>(
                record.LocationSource, false, out var source))
        {
            throw new InvalidDataException(
                "Stored land-location source is invalid.");
        }

        if (!Enum.GetNames<LandLocationVerificationStatus>()
                .Contains(record.LocationVerificationStatus, StringComparer.Ordinal)
            || !Enum.TryParse<LandLocationVerificationStatus>(
                record.LocationVerificationStatus, false, out var verificationStatus))
        {
            throw new InvalidDataException(
                "Stored land-location verification status is invalid.");
        }

        try
        {
            return LandLocation.Create(
                record.LocationLocalityName,
                source,
                record.LocationLocalityId,
                record.LocationLatitude,
                record.LocationLongitude,
                verificationStatus,
                record.LocationVerificationProvider,
                record.LocationVerifiedAtUtc);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "Stored land-location fields violate the domain contract.",
                exception);
        }
    }

    private static ReportedLandArea? RestoreReportedArea(LandRevisionRecord record)
    {
        var hasReportedArea = record.ReportedAreaOriginalValue.HasValue;

        if (!hasReportedArea)
        {
            if (record.ReportedAreaUnit is not null
                || record.ReportedAreaM2.HasValue
                || record.ReportedAreaSourceFileId.HasValue
                || record.ReportedAreaSourcePageNumber.HasValue
                || record.ReportedAreaSourceReferenceText is not null
                || record.ReportedAreaReviewStatus is not null)
            {
                throw new InvalidDataException(
                    "Stored reported-area fields are incomplete.");
            }

            return null;
        }

        if (record.ReportedAreaUnit is null
            || !record.ReportedAreaSourceFileId.HasValue
            || record.ReportedAreaReviewStatus is null)
        {
            throw new InvalidDataException(
                "Stored reported-area fields are incomplete.");
        }

        // Accept exact enum names only. Reject numeric values and incorrect casing.
        if (!Enum.GetNames<ReportedAreaUnit>()
                .Contains(record.ReportedAreaUnit, StringComparer.Ordinal)
            || !Enum.TryParse<ReportedAreaUnit>(
                record.ReportedAreaUnit, false, out var unit))
        {
            throw new InvalidDataException(
                "Stored reported-area unit is invalid.");
        }

        if (!Enum.GetNames<ReportedAreaReviewStatus>()
                .Contains(record.ReportedAreaReviewStatus, StringComparer.Ordinal)
            || !Enum.TryParse<ReportedAreaReviewStatus>(
                record.ReportedAreaReviewStatus, false, out var reviewStatus))
        {
            throw new InvalidDataException(
                "Stored reported-area review status is invalid.");
        }

        if (unit == ReportedAreaUnit.Unknown && record.ReportedAreaM2.HasValue)
        {
            throw new InvalidDataException(
                "Unknown reported-area units cannot have a converted area.");
        }

        if (unit != ReportedAreaUnit.Unknown && !record.ReportedAreaM2.HasValue)
        {
            throw new InvalidDataException(
                "A converted reported area is required for a known unit.");
        }

        var sourceFileId = record.ReportedAreaSourceFileId
            ?? throw new InvalidDataException(
                "Stored reported-area source is missing.");

        var originalValue = record.ReportedAreaOriginalValue
            ?? throw new InvalidDataException(
                "Stored reported-area value is missing.");

        var source = new LandAreaSourceReference(
            sourceFileId,
            record.ReportedAreaSourcePageNumber,
            record.ReportedAreaSourceReferenceText);

        var reported = new ReportedLandArea(
            originalValue,
            unit,
            source,
            reviewStatus);

        if (reported.AreaM2 != record.ReportedAreaM2)
        {
            throw new InvalidDataException(
                "Stored reported-area conversion is inconsistent.");
        }

        return reported;
    }
}
