using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MySql.EntityFrameworkCore.Extensions;

namespace BuildMind.Infrastructure.Persistence.Configurations.PlanEditor;

internal sealed class PlanEditCandidateRecordConfiguration
    : IEntityTypeConfiguration<PlanEditCandidateRecord>
{
    public void Configure(EntityTypeBuilder<PlanEditCandidateRecord> builder)
    {
        builder.ToTable("plan_edit_candidates", table =>
        {
            table.HasCheckConstraint(
                "ck_plan_candidates_geometry_size",
                FormattableString.Invariant(
                    $"OCTET_LENGTH(geometry_json) BETWEEN 1 AND {PlanRevisionRecord.ProvisionalGeometryMaxBytes}"));

            table.HasCheckConstraint(
                "ck_plan_candidates_expiry",
                "expires_at_utc > created_at_utc");

            table.HasCheckConstraint(
                "ck_plan_candidates_status",
                "BINARY status IN ('Pending', 'Applied', 'Rejected', 'Expired')");

            table.HasCheckConstraint(
                "ck_plan_candidates_applied_revision",
                "(status = 'Applied' AND applied_revision_id IS NOT NULL) OR " +
                "(status <> 'Applied' AND applied_revision_id IS NULL)");

            table.HasCheckConstraint(
                "ck_plan_candidates_digest_sizes",
                "OCTET_LENGTH(geometry_hash) = 32 AND " +
                "OCTET_LENGTH(validation_geometry_hash) = 32");

            table.HasCheckConstraint(
                "ck_plan_candidates_validation_binding",
                "geometry_hash = validation_geometry_hash");

            table.HasCheckConstraint(
                "ck_plan_candidates_validation_safe",
                "geometry_valid = 1 AND has_blocking_issues = 0");

            table.HasCheckConstraint(
                "ck_plan_candidates_issue_codes_json",
                "JSON_VALID(validation_issue_codes_json) = 1");
        });

        builder.HasKey(r => new
        {
            r.ProjectId,
            r.PlanId,
            r.CandidateId
        }).HasName("pk_plan_edit_candidates");

        builder.Property(r => r.ProjectId)
            .HasColumnName("project_id").ValueGeneratedNever();

        builder.Property(r => r.PlanId)
            .HasColumnName("plan_id").ValueGeneratedNever();

        builder.Property(r => r.CandidateId)
            .HasColumnName("candidate_id").ValueGeneratedNever();

        builder.Property(r => r.OwnerId)
            .HasColumnName("owner_id");

        builder.Property(r => r.BaseRevisionId)
            .HasColumnName("base_revision_id");

        builder.Property(r => r.LandRevisionId)
            .HasColumnName("land_revision_id");

        builder.Property(r => r.RequirementsRevisionId)
            .HasColumnName("requirements_revision_id");

        builder.Property(r => r.CommandId)
            .HasColumnName("command_id");

        builder.Property(r => r.GeometryJson)
            .HasColumnName("geometry_json")
            .HasColumnType("mediumtext")
            .ForMySQLHasCharset("utf8mb4");

        builder.Property(r => r.GeometryHash)
            .HasColumnName("geometry_hash")
            .HasColumnType("varbinary(32)")
            .HasConversion<PlanGeometryHashConverter>();

        builder.Property(r => r.GeometrySchemaVersion)
            .HasColumnName("geometry_schema_version")
            .HasMaxLength(64);

        builder.Property(r => r.ValidationId)
            .HasColumnName("validation_id");

        builder.Property(r => r.ValidatorVersion)
            .HasColumnName("validator_version")
            .HasMaxLength(64);

        builder.Property(r => r.ValidationGeometryHash)
            .HasColumnName("validation_geometry_hash")
            .HasColumnType("varbinary(32)")
            .HasConversion<PlanGeometryHashConverter>();

        builder.Property(r => r.GeometryValid)
            .HasColumnName("geometry_valid");

        builder.Property(r => r.RequirementsMatch)
            .HasColumnName("requirements_match");

        builder.Property(r => r.RegulatoryEvidenceStatus)
            .HasColumnName("regulatory_evidence_status")
            .HasMaxLength(32);

        builder.Property(r => r.HasBlockingIssues)
            .HasColumnName("has_blocking_issues");

        builder.Property(r => r.ValidationIssueCodesJson)
            .HasColumnName("validation_issue_codes_json")
            .HasColumnType("mediumtext")
            .ForMySQLHasCharset("utf8mb4");

        builder.Property(r => r.ValidatedAtUtc)
            .HasColumnName("validated_at_utc");

        builder.Property(r => r.CreatedAtUtc)
            .HasColumnName("created_at_utc");

        builder.Property(r => r.ExpiresAtUtc)
            .HasColumnName("expires_at_utc");

        builder.Property(r => r.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsConcurrencyToken();

        builder.Property(r => r.AppliedRevisionId)
            .HasColumnName("applied_revision_id");

        builder.HasOne<PlanRecord>().WithMany()
            .HasForeignKey(r => new { r.ProjectId, r.PlanId })
            .HasConstraintName("fk_plan_candidates_plans")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<PlanRevisionRecord>().WithMany()
            .HasForeignKey(r => new
            {
                r.ProjectId,
                r.PlanId,
                r.BaseRevisionId
            })
            .HasConstraintName("fk_plan_candidates_base_revision")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<PlanRevisionRecord>().WithMany()
            .HasForeignKey(r => new
            {
                r.ProjectId,
                r.PlanId,
                r.AppliedRevisionId
            })
            .HasConstraintName("fk_plan_candidates_applied_revision")
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasIndex(r => new { r.ProjectId, r.PlanId, r.AppliedRevisionId })
            .HasDatabaseName("ix_plan_candidates_applied_revision");

        builder.HasIndex(r => new { r.ProjectId, r.PlanId, r.BaseRevisionId })
            .HasDatabaseName("ix_plan_candidates_base_revision");

        builder.HasIndex(r => new
        {
            r.ProjectId,
            r.PlanId,
            r.Status,
            r.ExpiresAtUtc
        }).HasDatabaseName("ix_plan_candidates_status_expiry");
    }
}
