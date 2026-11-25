using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildMind.Infrastructure.Persistence.Configurations.PlanEditor;

internal sealed class FinalPlanConfirmationRecordConfiguration
    : IEntityTypeConfiguration<FinalPlanConfirmationRecord>
{
    public void Configure(
        EntityTypeBuilder<FinalPlanConfirmationRecord> builder)
    {
        builder.ToTable("final_plan_confirmations", table =>
        {
            table.HasCheckConstraint(
                "ck_final_confirmations_geometry_hash",
                "OCTET_LENGTH(geometry_hash) = 32");
        });

        builder.HasKey(r => new
        {
            r.ProjectId,
            r.PlanId,
            r.ConfirmationId
        }).HasName("pk_final_plan_confirmations");

        builder.Property(r => r.ProjectId)
            .HasColumnName("project_id")
            .ValueGeneratedNever();

        builder.Property(r => r.PlanId)
            .HasColumnName("plan_id")
            .ValueGeneratedNever();

        builder.Property(r => r.ConfirmationId)
            .HasColumnName("confirmation_id")
            .ValueGeneratedNever();

        builder.Property(r => r.ExactRevisionId)
            .HasColumnName("exact_revision_id");

        builder.Property(r => r.LandRevisionId)
            .HasColumnName("land_revision_id");

        builder.Property(r => r.RequirementsRevisionId)
            .HasColumnName("requirements_revision_id");

        builder.Property(r => r.GeometryHash)
            .HasColumnName("geometry_hash")
            .HasColumnType("varbinary(32)")
            .HasConversion<PlanGeometryHashConverter>();

        builder.Property(r => r.ValidationEvidenceId)
            .HasColumnName("validation_evidence_id");

        builder.Property(r => r.ConfirmedBy)
            .HasColumnName("confirmed_by");

        builder.Property(r => r.WarningAcknowledged)
            .HasColumnName("warning_acknowledged");

        builder.Property(r => r.ConfirmedAtUtc)
            .HasColumnName("confirmed_at_utc");

        builder.HasOne<PlanRecord>()
            .WithMany()
            .HasForeignKey(r => new
            {
                r.ProjectId,
                r.PlanId
            })
            .HasConstraintName("fk_final_confirmations_plans")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<PlanRevisionRecord>()
            .WithMany()
            .HasForeignKey(r => new
            {
                r.ProjectId,
                r.PlanId,
                r.ExactRevisionId
            })
            .HasConstraintName("fk_final_confirmations_revision")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => new { r.ProjectId, r.PlanId, r.ExactRevisionId })
            .HasDatabaseName("ix_final_confirmations_exact_revision");

        builder.HasIndex(r => new
        {
            r.ProjectId,
            r.PlanId,
            r.ConfirmedAtUtc
        }).HasDatabaseName("ix_final_confirmations_time");
    }
}
