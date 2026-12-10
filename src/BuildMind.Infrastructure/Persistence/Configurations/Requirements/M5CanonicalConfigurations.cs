using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace BuildMind.Infrastructure.Persistence.Configurations.Requirements;

internal sealed class M5RequirementConfirmationConfiguration : IEntityTypeConfiguration<M5RequirementConfirmationRecord>
{
    public void Configure(EntityTypeBuilder<M5RequirementConfirmationRecord> b)
    {
        b.ToTable("requirement_confirmations", t => t.HasCheckConstraint("ck_requirement_confirmations_state", "revision_number > 0 AND confirmed_auth_version > 0 AND CHAR_LENGTH(snapshot_sha256) = 64 AND ((revoked_at_utc IS NULL AND revoked_actor_id IS NULL AND revoke_operation_id IS NULL) OR (revoked_at_utc >= confirmed_at_utc AND revoked_actor_id IS NOT NULL AND revoke_operation_id IS NOT NULL AND revoked_at_utc IS NOT NULL))"));
        b.HasKey(r => new { r.ProjectId, r.RevisionId }).HasName("pk_requirement_confirmations");
        b.Property(r => r.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        b.Property(r => r.RevisionId).HasColumnName("revision_id").ValueGeneratedNever();
        b.Property(r => r.ConfirmationId).HasColumnName("confirmation_id");
        b.Property(r => r.RevisionNumber).HasColumnName("revision_number");
        b.Property(r => r.SnapshotSha256).HasColumnName("snapshot_sha256").HasMaxLength(64);
        b.Property(r => r.ConfirmedActorId).HasColumnName("confirmed_actor_id");
        b.Property(r => r.ConfirmedAuthVersion).HasColumnName("confirmed_auth_version");
        b.Property(r => r.ConfirmedAtUtc).HasColumnName("confirmed_at_utc");
        b.Property(r => r.RevokedAtUtc).HasColumnName("revoked_at_utc");
        b.Property(r => r.RevokedActorId).HasColumnName("revoked_actor_id");
        b.Property(r => r.RevokeOperationId).HasColumnName("revoke_operation_id");
        b.HasOne<RequirementRevisionRecord>().WithMany().HasForeignKey(r => new { r.ProjectId, r.RevisionId }).HasPrincipalKey(r => new { r.ProjectId, r.Id }).HasConstraintName("fk_requirement_confirmations_project_id_revision_id").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => new { r.ProjectId, r.RevisionId }).HasDatabaseName("ix_requirement_confirmations_project_id_revision_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.ConfirmedActorId).HasConstraintName("fk_requirement_confirmations_confirmed_actor_id").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => r.ConfirmedActorId).HasDatabaseName("ix_requirement_confirmations_confirmed_actor_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.RevokedActorId).HasConstraintName("fk_requirement_confirmations_revoked_actor_id").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => r.RevokedActorId).HasDatabaseName("ix_requirement_confirmations_revoked_actor_id");
        b.HasIndex(r => r.ConfirmationId).HasDatabaseName("ux_requirement_confirmations_confirmation_id").IsUnique();
        b.HasIndex(r => r.RevokeOperationId).HasDatabaseName("ux_requirement_confirmations_revoke_operation_id").IsUnique();
    }
}
