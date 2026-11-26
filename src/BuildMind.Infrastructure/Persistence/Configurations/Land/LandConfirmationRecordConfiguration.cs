using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildMind.Infrastructure.Persistence.Configurations.Land;

internal sealed class LandConfirmationRecordConfiguration
    : IEntityTypeConfiguration<LandConfirmationRecord>
{
    public void Configure(EntityTypeBuilder<LandConfirmationRecord> builder)
    {
        builder.ToTable("land_confirmations");

        builder.HasKey(x => x.Id).HasName("pk_land_confirmations");

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.LandRevisionId).HasColumnName("land_revision_id").IsRequired();
        builder.Property(x => x.ConfirmedByUserId).HasColumnName("confirmed_by_user_id").IsRequired();
        builder.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc").IsRequired();

        builder.HasOne<ProjectRecord>()
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .HasConstraintName("fk_land_confirmations_projects")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<LandRevisionRecord>()
            .WithMany()
            .HasForeignKey(x => x.LandRevisionId)
            .HasConstraintName("fk_land_confirmations_revisions")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.LandRevisionId)
            .HasDatabaseName("ix_land_confirmations_land_revision_id");
        builder.HasIndex(x => new { x.ProjectId, x.LandRevisionId })
            .IsUnique()
            .HasDatabaseName("ux_land_confirmations_project_revision");
    }
}
