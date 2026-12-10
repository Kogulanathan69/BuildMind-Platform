using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Configurations.PlanEditor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MySql.EntityFrameworkCore.Extensions;

namespace BuildMind.Infrastructure.Persistence.Configurations.Land;

internal sealed class LandRevisionRecordConfiguration
    : IEntityTypeConfiguration<LandRevisionRecord>
{
    public void Configure(EntityTypeBuilder<LandRevisionRecord> builder)
    {
        builder.ToTable("land_revisions", table =>
        {
            table.HasCheckConstraint(
                "ck_land_revisions_revision_number",
                "revision_number > 0");

            table.HasCheckConstraint(
                "ck_land_revisions_area",
                "area_m2 > 0 AND (perimeter_m IS NULL OR perimeter_m > 0)");

            table.HasCheckConstraint(
                "ck_land_revisions_edge_count",
                "edge_count >= 3");

            table.HasCheckConstraint(
                "ck_land_revisions_geometry_json_valid",
                "JSON_VALID(boundary_geometry_json)");

            table.HasCheckConstraint(
                "ck_land_revisions_geometry_hash_size",
                "OCTET_LENGTH(geometry_hash) = 32");

            table.HasCheckConstraint(
                "ck_land_revisions_location",
                """
                (
                    location_locality_id IS NULL
                    AND location_locality_name IS NULL
                    AND location_latitude IS NULL
                    AND location_longitude IS NULL
                    AND location_source IS NULL
                    AND location_verification_status IS NULL
                    AND location_verification_provider IS NULL
                    AND location_verified_at_utc IS NULL
                )
                OR
                (
                    location_locality_name IS NOT NULL
                    AND CHAR_LENGTH(TRIM(location_locality_name)) BETWEEN 1 AND 200
                    AND (
                        location_locality_id IS NULL
                        OR CHAR_LENGTH(TRIM(location_locality_id)) BETWEEN 1 AND 100
                    )
                    AND location_source IS NOT NULL
                    AND location_source IN ('UserSelected', 'SurveyDocument', 'GeocodingProvider')
                    AND location_verification_status IS NOT NULL
                    AND location_verification_status IN ('NotVerified', 'Verified')
                    AND (
                        (location_latitude IS NULL AND location_longitude IS NULL)
                        OR
                        (
                            location_latitude IS NOT NULL
                            AND location_longitude IS NOT NULL
                            AND location_latitude BETWEEN -90 AND 90
                            AND location_longitude BETWEEN -180 AND 180
                        )
                    )
                    AND (
                        (
                            location_verification_status = 'NotVerified'
                            AND location_verification_provider IS NULL
                            AND location_verified_at_utc IS NULL
                        )
                        OR
                        (
                            location_verification_status = 'Verified'
                            AND location_source = 'GeocodingProvider'
                            AND location_verification_provider IS NOT NULL
                            AND CHAR_LENGTH(TRIM(location_verification_provider)) BETWEEN 1 AND 100
                            AND location_verified_at_utc IS NOT NULL
                        )
                    )
                )
                """);

            table.HasCheckConstraint(
                "ck_land_revisions_reported_area",
                """
                (
                    reported_area_original_value IS NULL
                    AND reported_area_unit IS NULL
                    AND reported_area_m2 IS NULL
                    AND reported_area_source_file_id IS NULL
                    AND reported_area_source_page_number IS NULL
                    AND reported_area_source_reference_text IS NULL
                    AND reported_area_review_status IS NULL
                )
                OR
                (
                    reported_area_original_value IS NOT NULL
                    AND reported_area_original_value > 0
                    AND reported_area_unit IS NOT NULL
                    AND reported_area_unit IN ('M2', 'FT2', 'Unknown')
                    AND reported_area_source_file_id IS NOT NULL
                    AND reported_area_review_status IS NOT NULL
                    AND reported_area_review_status IN
                        ('Unreviewed', 'ManualReviewRequired', 'ManuallyReviewed')
                    AND (
                        (
                            reported_area_unit = 'Unknown'
                            AND reported_area_m2 IS NULL
                        )
                        OR
                        (
                            reported_area_unit IN ('M2', 'FT2')
                            AND reported_area_m2 IS NOT NULL
                            AND reported_area_m2 > 0
                        )
                    )
                    AND (
                        reported_area_source_page_number IS NULL
                        OR reported_area_source_page_number > 0
                    )
                )
                """);
        });

        builder.HasKey(r => r.Id)
            .HasName("pk_land_revisions");

        builder.Property(r => r.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(r => r.ProjectId)
            .HasColumnName("project_id")
            .IsRequired();

        builder.Property(r => r.RevisionNumber)
            .HasColumnName("revision_number")
            .IsRequired();

        builder.Property(r => r.GeometrySchemaVersion)
            .HasColumnName("geometry_schema_version")
            .HasMaxLength(LandRevisionRecord.VersionMaxLength)
            .IsRequired();

        builder.Property(r => r.BoundaryGeometryJson)
            .HasColumnName("boundary_geometry_json")
            .HasColumnType("mediumtext")
            .ForMySQLHasCharset("utf8mb4")
            .IsRequired();

        builder.Property(r => r.GeometryHash)
            .HasColumnName("geometry_hash")
            .HasColumnType("varbinary(32)")
            .HasConversion<PlanGeometryHashConverter>()
            .IsRequired();

        builder.Property(r => r.AreaM2)
            .HasColumnName("area_m2")
            .IsRequired();

        builder.Property(r => r.PerimeterM)
            .HasColumnName("perimeter_m");

        builder.Property(r => r.LandJson)
            .HasColumnName("land_json")
            .HasColumnType("mediumtext")
            .ForMySQLHasCharset("utf8mb4")
            .IsRequired();

        builder.Property(r => r.EdgeCount)
            .HasColumnName("edge_count")
            .IsRequired();

        builder.Property(r => r.SurveyId)
            .HasColumnName("survey_id");

        builder.Property(r => r.CreatedBy)
            .HasColumnName("created_by");

        builder.Property(r => r.FrameJson)
            .HasColumnName("frame_json")
            .HasColumnType("mediumtext");

        builder.Property(r => r.GeometryDigest)
            .HasColumnName("geometry_digest")
            .HasMaxLength(64)
            .IsFixedLength();

        builder.Property(r => r.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .IsRequired();

        builder.Property(r => r.ReportedAreaOriginalValue)
            .HasColumnName("reported_area_original_value");

        builder.Property(r => r.ReportedAreaUnit)
            .HasColumnName("reported_area_unit")
            .HasMaxLength(LandRevisionRecord.ReportedAreaUnitMaxLength);

        builder.Property(r => r.ReportedAreaM2)
            .HasColumnName("reported_area_m2");

        builder.Property(r => r.ReportedAreaSourceFileId)
            .HasColumnName("reported_area_source_file_id");

        builder.Property(r => r.ReportedAreaSourcePageNumber)
            .HasColumnName("reported_area_source_page_number");

        builder.Property(r => r.ReportedAreaSourceReferenceText)
            .HasColumnName("reported_area_source_reference_text")
            .HasMaxLength(LandRevisionRecord.SourceReferenceTextMaxLength);

        builder.Property(r => r.ReportedAreaReviewStatus)
            .HasColumnName("reported_area_review_status")
            .HasMaxLength(LandRevisionRecord.ReviewStatusMaxLength);

        builder.Property(r => r.MeasurementBasis)
            .HasColumnName("measurement_basis")
            .HasMaxLength(40);

        builder.Property(r => r.LocationLocalityId)
            .HasColumnName("location_locality_id")
            .HasMaxLength(LandRevisionRecord.LocationLocalityIdMaxLength);

        builder.Property(r => r.LocationLocalityName)
            .HasColumnName("location_locality_name")
            .HasMaxLength(LandRevisionRecord.LocationLocalityNameMaxLength);

        builder.Property(r => r.LocationLatitude)
            .HasColumnName("location_latitude");

        builder.Property(r => r.LocationLongitude)
            .HasColumnName("location_longitude");

        builder.Property(r => r.LocationSource)
            .HasColumnName("location_source")
            .HasMaxLength(LandRevisionRecord.LocationEnumMaxLength);

        builder.Property(r => r.LocationVerificationStatus)
            .HasColumnName("location_verification_status")
            .HasMaxLength(LandRevisionRecord.LocationEnumMaxLength);

        builder.Property(r => r.LocationVerificationProvider)
            .HasColumnName("location_verification_provider")
            .HasMaxLength(LandRevisionRecord.LocationVerificationProviderMaxLength);

        builder.Property(r => r.LocationVerifiedAtUtc)
            .HasColumnName("location_verified_at_utc");

        builder.HasOne<ProjectRecord>()
            .WithMany()
            .HasForeignKey(r => r.ProjectId)
            .HasConstraintName("fk_land_revisions_projects_project_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserRecord>()
            .WithMany()
            .HasForeignKey(r => r.CreatedBy)
            .HasConstraintName("fk_land_revisions_users_created_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => r.CreatedBy)
            .HasDatabaseName("ix_land_revisions_created_by");

        builder.HasIndex(r => new { r.ProjectId, r.RevisionNumber })
            .IsUnique()
            .HasDatabaseName("ux_land_revisions_project_id_revision_number");
    }
}

