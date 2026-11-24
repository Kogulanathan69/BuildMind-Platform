using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Configurations.PlanEditor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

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
                "area_m2 > 0 AND perimeter_m > 0");

            table.HasCheckConstraint(
                "ck_land_revisions_geometry_hash_size",
                "OCTET_LENGTH(geometry_hash) = 32");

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
            .HasColumnType("json")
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
            .HasColumnName("perimeter_m")
            .IsRequired();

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

        builder.HasOne<ProjectRecord>()
            .WithMany()
            .HasForeignKey(r => r.ProjectId)
            .HasConstraintName("fk_land_revisions_projects_project_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => new { r.ProjectId, r.RevisionNumber })
            .IsUnique()
            .HasDatabaseName("ux_land_revisions_project_id_revision_number");
    }
}

