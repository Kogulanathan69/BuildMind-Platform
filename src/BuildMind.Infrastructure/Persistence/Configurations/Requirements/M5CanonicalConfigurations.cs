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

internal sealed class M5ReportConfiguration : IEntityTypeConfiguration<M5ReportRecord>
{
    public void Configure(EntityTypeBuilder<M5ReportRecord> b)
    {
        b.ToTable("preliminary_reports", t => t.HasCheckConstraint("ck_preliminary_reports_state", "(status = 'Pending' AND content_sha256 IS NULL AND content_length IS NULL AND published_at_utc IS NULL) OR (status = 'Published' AND content_sha256 IS NOT NULL AND CHAR_LENGTH(content_sha256) = 64 AND content_length > 0 AND content_length IS NOT NULL AND published_at_utc IS NOT NULL AND published_at_utc >= created_at_utc) OR (status = 'Failed' AND content_sha256 IS NULL AND content_length IS NULL AND published_at_utc IS NULL)"));
        b.HasKey(r => new { r.ProjectId, r.ReportId }).HasName("pk_preliminary_reports");
        b.Property(r => r.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        b.Property(r => r.ReportId).HasColumnName("report_id").ValueGeneratedNever();
        b.Property(r => r.PlanId).HasColumnName("plan_id");
        b.Property(r => r.ConfirmationId).HasColumnName("confirmation_id");
        b.Property(r => r.CreatedBy).HasColumnName("created_by");
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(r => r.Status).HasColumnName("status").HasMaxLength(64);
        b.Property(r => r.StateVersion).HasColumnName("state_version").HasDefaultValue(1L);
        b.Property(r => r.StatePayload).HasColumnName("state_payload").HasColumnType("mediumtext");
        b.Property(r => r.StateSha256).HasColumnName("state_sha256").HasMaxLength(64);
        b.Property(r => r.ContentSha256).HasColumnName("content_sha256").HasMaxLength(64);
        b.Property(r => r.ContentLength).HasColumnName("content_length");
        b.Property(r => r.PublishedAtUtc).HasColumnName("published_at_utc");
        b.HasOne<FinalPlanConfirmationRecord>().WithMany().HasForeignKey(r => new { r.ProjectId, r.PlanId, r.ConfirmationId }).HasConstraintName("fk_preliminary_reports_project_id_plan_id_confirmation_id").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => new { r.ProjectId, r.PlanId, r.ConfirmationId }).HasDatabaseName("ix_preliminary_reports_project_id_plan_id_confirmation_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.CreatedBy).HasConstraintName("fk_preliminary_reports_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => r.CreatedBy).HasDatabaseName("ix_preliminary_reports_created_by");
    }
}

internal sealed class M5ArchitectRequestConfiguration : IEntityTypeConfiguration<M5ArchitectRequestRecord>
{
    public void Configure(EntityTypeBuilder<M5ArchitectRequestRecord> b)
    {
        b.ToTable("architect_requests");
        b.HasKey(r => new { r.ProjectId, r.RequestId }).HasName("pk_architect_requests");
        b.Property(r => r.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        b.Property(r => r.RequestId).HasColumnName("request_id").ValueGeneratedNever();
        b.Property(r => r.ReportId).HasColumnName("report_id");
        b.Property(r => r.StateVersion).HasColumnName("state_version").HasDefaultValue(1L);
        b.Property(r => r.StatePayload).HasColumnName("state_payload").HasColumnType("mediumtext");
        b.Property(r => r.StateSha256).HasColumnName("state_sha256").HasMaxLength(64);
        b.Property(r => r.RequestedBy).HasColumnName("requested_by");
        b.Property(r => r.RecipientId).HasColumnName("recipient_id");
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasOne<M5ReportRecord>().WithMany().HasForeignKey(r => new { r.ProjectId, r.ReportId }).HasConstraintName("fk_architect_requests_project_id_report_id").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => new { r.ProjectId, r.ReportId }).HasDatabaseName("ix_architect_requests_project_id_report_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.RequestedBy).HasConstraintName("fk_architect_requests_requested_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => r.RequestedBy).HasDatabaseName("ix_architect_requests_requested_by");
    }
}

internal sealed class M5ShareConsentConfiguration : IEntityTypeConfiguration<M5ShareConsentRecord>
{
    public void Configure(EntityTypeBuilder<M5ShareConsentRecord> b)
    {
        b.ToTable("share_consents", t => t.HasCheckConstraint("ck_share_consents_state", "(withdrawn_at_utc IS NULL AND withdrawn_by IS NULL) OR (withdrawn_at_utc IS NOT NULL AND withdrawn_by IS NOT NULL AND withdrawn_at_utc >= granted_at_utc)"));
        b.HasKey(r => new { r.ProjectId, r.ConsentId }).HasName("pk_share_consents");
        b.Property(r => r.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        b.Property(r => r.RequestId).HasColumnName("request_id");
        b.Property(r => r.ConsentId).HasColumnName("consent_id").ValueGeneratedNever();
        b.Property(r => r.GrantedBy).HasColumnName("granted_by");
        b.Property(r => r.PolicyVersion).HasColumnName("policy_version").HasMaxLength(64);
        b.Property(r => r.DocumentsJson).HasColumnName("documents_json").HasColumnType("json");
        b.Property(r => r.GrantedAtUtc).HasColumnName("granted_at_utc");
        b.Property(r => r.WithdrawnAtUtc).HasColumnName("withdrawn_at_utc");
        b.Property(r => r.WithdrawnBy).HasColumnName("withdrawn_by");
        b.HasOne<M5ArchitectRequestRecord>().WithMany().HasForeignKey(r => new { r.ProjectId, r.RequestId }).HasConstraintName("fk_share_consents_project_id_request_id").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => new { r.ProjectId, r.RequestId }).HasDatabaseName("ix_share_consents_project_id_request_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.GrantedBy).HasConstraintName("fk_share_consents_granted_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => r.GrantedBy).HasDatabaseName("ix_share_consents_granted_by");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.WithdrawnBy).HasConstraintName("fk_share_consents_withdrawn_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => r.WithdrawnBy).HasDatabaseName("ix_share_consents_withdrawn_by");
    }
}


internal sealed class M5RequirementMutationReceiptConfiguration : IEntityTypeConfiguration<M5RequirementMutationReceiptRecord>
{
    public void Configure(EntityTypeBuilder<M5RequirementMutationReceiptRecord> b)
    {
        b.ToTable("m5_requirement_mutation_receipts", t => t.HasCheckConstraint("ck_m5_requirement_receipt_version", "authorization_version > 0"));
        b.HasKey(r => r.OperationKey).HasName("pk_m5_requirement_mutation_receipts");
        b.Property(r => r.OperationKey).HasColumnName("operation_key").HasColumnType("char(32)").HasMaxLength(32).ValueGeneratedNever();
        b.Property(r => r.ProjectKey).HasColumnName("project_key").HasColumnType("char(32)").HasMaxLength(32);
        b.Property(r => r.ActorKey).HasColumnName("actor_key").HasColumnType("char(32)").HasMaxLength(32);
        b.Property(r => r.AuthorizationVersion).HasColumnName("authorization_version");
        b.Property(r => r.Fingerprint).HasColumnName("fingerprint").HasColumnType("char(64)").HasMaxLength(64);
        b.Property(r => r.RevisionKey).HasColumnName("revision_key").HasColumnType("char(32)").HasMaxLength(32);
        b.Property(r => r.FingerprintProfile).HasColumnName("fingerprint_profile").HasMaxLength(128);
        b.HasIndex(r => r.ProjectKey).HasDatabaseName("ix_m5_requirement_receipt_project");
    }
}
