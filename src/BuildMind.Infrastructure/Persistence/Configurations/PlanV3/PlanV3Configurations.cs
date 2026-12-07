using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanV3;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildMind.Infrastructure.Persistence.Configurations.PlanV3;

// V3 persistence (WP12). Every table is owner-scoped (FK to users) and project-scoped (FK to projects, restrict on
// delete). Revisions are append-only: uniqueness on (plan, revision) is the optimistic-concurrency guard for the next
// revision, and no code path updates or deletes a revision row.

internal sealed class PlanRevisionV3RecordConfiguration : IEntityTypeConfiguration<PlanRevisionV3Record>
{
    public void Configure(EntityTypeBuilder<PlanRevisionV3Record> b)
    {
        b.ToTable("plan_revisions_v3");
        b.HasIndex(r => r.ProjectId).HasDatabaseName("ix_plan_revisions_v3_project_id");
        b.HasKey(r => r.Id).HasName("pk_plan_revisions_v3");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.PlanId).HasColumnName("plan_id").IsRequired();
        b.Property(r => r.Revision).HasColumnName("revision").IsRequired();
        b.Property(r => r.IntegrityHash).HasColumnName("integrity_hash").HasMaxLength(71).IsRequired();
        b.Property(r => r.ParentIntegrityHash).HasColumnName("parent_integrity_hash").HasMaxLength(71);
        b.Property(r => r.GeometryJson).HasColumnName("geometry_json").HasColumnType("longtext").IsRequired();
        b.Property(r => r.Source).HasColumnName("source").HasMaxLength(16).IsRequired();
        b.Property(r => r.ChangeSummary).HasColumnName("change_summary").HasMaxLength(500);
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.Property(r => r.RegulationContextJson).HasColumnName("regulation_context_json").HasColumnType("json");
        b.HasIndex(r => new { r.PlanId, r.Revision }).IsUnique().HasDatabaseName("ux_plan_revisions_v3_plan_revision");
        b.HasIndex(r => r.IntegrityHash).IsUnique().HasDatabaseName("ux_plan_revisions_v3_integrity_hash");
        b.HasIndex(r => new { r.OwnerId, r.ProjectId }).HasDatabaseName("ix_plan_revisions_v3_owner_project");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_plan_revisions_v3_users_owner_id");
        b.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_plan_revisions_v3_projects_project_id");
    }
}

internal sealed class RefinementProposalV3RecordConfiguration : IEntityTypeConfiguration<RefinementProposalV3Record>
{
    public void Configure(EntityTypeBuilder<RefinementProposalV3Record> b)
    {
        b.ToTable("refinement_proposals_v3");
        b.HasIndex(r => r.ProjectId).HasDatabaseName("ix_refinement_proposals_v3_project_id");
        b.HasKey(r => r.Id).HasName("pk_refinement_proposals_v3");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.ProposalId).HasColumnName("proposal_id").HasMaxLength(32).IsRequired();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.PlanId).HasColumnName("plan_id").IsRequired();
        b.Property(r => r.BaseRevision).HasColumnName("base_revision").IsRequired();
        b.Property(r => r.BaseIntegrityHash).HasColumnName("base_integrity_hash").HasMaxLength(71).IsRequired();
        b.Property(r => r.Kind).HasColumnName("kind").HasMaxLength(24).IsRequired();
        b.Property(r => r.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        b.Property(r => r.RequestText).HasColumnName("request_text").HasMaxLength(500).IsRequired();
        b.Property(r => r.Interpreter).HasColumnName("interpreter").HasMaxLength(64).IsRequired();
        b.Property(r => r.OperationsJson).HasColumnName("operations_json").HasColumnType("mediumtext");
        b.Property(r => r.ResultIntegrityHash).HasColumnName("result_integrity_hash").HasMaxLength(71);
        b.Property(r => r.RequirementsPatchJson).HasColumnName("requirements_patch_json").HasColumnType("text");
        b.Property(r => r.State).HasColumnName("state").HasMaxLength(16).IsRequired();
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.Property(r => r.RowVersion).HasColumnName("row_version").IsConcurrencyToken().IsRequired();
        b.HasIndex(r => new { r.OwnerId, r.PlanId, r.ProposalId }).IsUnique().HasDatabaseName("ux_refinement_proposals_v3_owner_plan_proposal");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_refinement_proposals_v3_users_owner_id");
        b.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_refinement_proposals_v3_projects_project_id");
    }
}

internal sealed class ArtifactJobV3RecordConfiguration : IEntityTypeConfiguration<ArtifactJobV3Record>
{
    public void Configure(EntityTypeBuilder<ArtifactJobV3Record> b)
    {
        b.ToTable("artifact_jobs_v3");
        b.HasIndex(r => r.ProjectId).HasDatabaseName("ix_artifact_jobs_v3_project_id");
        b.HasKey(r => r.Id).HasName("pk_artifact_jobs_v3");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.PlanId).HasColumnName("plan_id").IsRequired();
        b.Property(r => r.Revision).HasColumnName("revision").IsRequired();
        b.Property(r => r.GeometryHash).HasColumnName("geometry_hash").HasMaxLength(71).IsRequired();
        b.Property(r => r.KindsCsv).HasColumnName("kinds").HasMaxLength(64).IsRequired();
        b.Property(r => r.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(64).IsRequired();
        b.Property(r => r.State).HasColumnName("state").HasMaxLength(16).IsRequired();
        b.Property(r => r.Attempts).HasColumnName("attempts").IsRequired();
        b.Property(r => r.CancelRequested).HasColumnName("cancel_requested").IsRequired();
        b.Property(r => r.ArtifactsDone).HasColumnName("artifacts_done").IsRequired();
        b.Property(r => r.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.Property(r => r.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc");
        b.Property(r => r.CompletedAtUtc).HasColumnName("completed_at_utc");
        b.Property(r => r.Version).HasColumnName("version").IsConcurrencyToken().IsRequired();
        b.HasIndex(r => new { r.OwnerId, r.IdempotencyKey }).IsUnique().HasDatabaseName("ux_artifact_jobs_v3_owner_idempotency");
        b.HasIndex(r => new { r.State, r.NextAttemptAtUtc, r.CreatedAtUtc }).HasDatabaseName("ix_artifact_jobs_v3_due");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_artifact_jobs_v3_users_owner_id");
        b.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_artifact_jobs_v3_projects_project_id");
    }
}

internal sealed class ArtifactV3RecordConfiguration : IEntityTypeConfiguration<ArtifactV3Record>
{
    public void Configure(EntityTypeBuilder<ArtifactV3Record> b)
    {
        b.ToTable("artifacts_v3");
        b.HasIndex(r => r.JobId).HasDatabaseName("ix_artifacts_v3_job_id");
        b.HasKey(r => r.Id).HasName("pk_artifacts_v3");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.PlanId).HasColumnName("plan_id").IsRequired();
        b.Property(r => r.Revision).HasColumnName("revision").IsRequired();
        b.Property(r => r.GeometryHash).HasColumnName("geometry_hash").HasMaxLength(71).IsRequired();
        b.Property(r => r.JobId).HasColumnName("job_id").IsRequired();
        b.Property(r => r.Kind).HasColumnName("kind").HasMaxLength(16).IsRequired();
        b.Property(r => r.FileName).HasColumnName("file_name").HasMaxLength(120).IsRequired();
        b.Property(r => r.MediaType).HasColumnName("media_type").HasMaxLength(64).IsRequired();
        b.Property(r => r.SizeBytes).HasColumnName("size_bytes").IsRequired();
        b.Property(r => r.Sha256).HasColumnName("sha256").HasMaxLength(64).IsRequired();
        b.Property(r => r.DrawingsVersion).HasColumnName("drawings_version").HasMaxLength(32).IsRequired();
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.Property(r => r.ExpiresAtUtc).HasColumnName("expires_at_utc").IsRequired();
        b.HasIndex(r => new { r.OwnerId, r.JobId }).HasDatabaseName("ix_artifacts_v3_owner_job");
        b.HasIndex(r => r.ExpiresAtUtc).HasDatabaseName("ix_artifacts_v3_expires");
        b.HasOne<ArtifactJobV3Record>().WithMany().HasForeignKey(r => r.JobId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_artifacts_v3_artifact_jobs_v3_job_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_artifacts_v3_users_owner_id");
    }
}

internal sealed class RequirementsRevisionV3RecordConfiguration : IEntityTypeConfiguration<RequirementsRevisionV3Record>
{
    public void Configure(EntityTypeBuilder<RequirementsRevisionV3Record> b)
    {
        b.ToTable("requirements_revisions_v3");
        b.HasIndex(r => r.OwnerId).HasDatabaseName("ix_requirements_revisions_v3_owner_id");
        b.HasKey(r => r.Id).HasName("pk_requirements_revisions_v3");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.Revision).HasColumnName("revision").IsRequired();
        b.Property(r => r.PayloadJson).HasColumnName("payload_json").HasColumnType("mediumtext").IsRequired();
        b.Property(r => r.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(71).IsRequired();
        b.Property(r => r.Valid).HasColumnName("valid").IsRequired();
        b.Property(r => r.ConflictsJson).HasColumnName("conflicts_json").HasColumnType("mediumtext").IsRequired();
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.HasIndex(r => new { r.ProjectId, r.Revision }).IsUnique().HasDatabaseName("ux_requirements_revisions_v3_project_revision");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_requirements_revisions_v3_users_owner_id");
        b.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_requirements_revisions_v3_projects_project_id");
    }
}

internal sealed class ArchitectReviewV3RecordConfiguration : IEntityTypeConfiguration<ArchitectReviewV3Record>
{
    public void Configure(EntityTypeBuilder<ArchitectReviewV3Record> b)
    {
        b.ToTable("architect_reviews_v3");
        b.HasIndex(r => r.ArtifactJobId).HasDatabaseName("ix_architect_reviews_v3_artifact_job_id");
        b.HasKey(r => r.Id).HasName("pk_architect_reviews_v3");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ArchitectId).HasColumnName("architect_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.PlanId).HasColumnName("plan_id").IsRequired();
        b.Property(r => r.Revision).HasColumnName("revision").IsRequired();
        b.Property(r => r.IntegrityHash).HasColumnName("integrity_hash").HasMaxLength(71).IsRequired();
        b.Property(r => r.ArtifactJobId).HasColumnName("artifact_job_id").IsRequired();
        b.Property(r => r.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        b.Property(r => r.PolicyVersion).HasColumnName("policy_version").HasMaxLength(128).IsRequired();
        b.Property(r => r.EntriesJson).HasColumnName("entries_json").HasColumnType("json").IsRequired();
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.Property(r => r.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        b.Property(r => r.Version).HasColumnName("version").IsConcurrencyToken().IsRequired();
        b.HasIndex(r => new { r.ArchitectId, r.UpdatedAtUtc }).HasDatabaseName("ix_architect_reviews_v3_architect");
        b.HasIndex(r => new { r.OwnerId, r.ProjectId }).HasDatabaseName("ix_architect_reviews_v3_owner_project");
        b.HasOne<ArtifactJobV3Record>().WithMany().HasForeignKey(r => r.ArtifactJobId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_architect_reviews_v3_artifact_jobs_v3_job_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_architect_reviews_v3_users_owner_id");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.ArchitectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_architect_reviews_v3_users_architect_id");
    }
}

internal sealed class GenerationAlternativeV3RecordConfiguration : IEntityTypeConfiguration<GenerationAlternativeV3Record>
{
    public void Configure(EntityTypeBuilder<GenerationAlternativeV3Record> b)
    {
        b.ToTable("generation_alternatives_v3");
        b.HasIndex(r => r.ProjectId).HasDatabaseName("ix_generation_alternatives_v3_project_id");
        b.HasKey(r => r.Id).HasName("pk_generation_alternatives_v3");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.JobId).HasColumnName("job_id").IsRequired();
        b.Property(r => r.PlanId).HasColumnName("plan_id").IsRequired();
        b.Property(r => r.AlternativeId).HasColumnName("alternative_id").HasMaxLength(64).IsRequired();
        b.Property(r => r.Strategy).HasColumnName("strategy").HasMaxLength(64).IsRequired();
        b.Property(r => r.Footprint).HasColumnName("footprint").HasMaxLength(32).IsRequired();
        b.Property(r => r.Ordinal).HasColumnName("ordinal").IsRequired();
        b.Property(r => r.PayloadJson).HasColumnName("payload_json").HasColumnType("json").IsRequired();
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.HasIndex(r => new { r.JobId, r.AlternativeId }).IsUnique().HasDatabaseName("ux_generation_alternatives_v3_job_alt");
        b.HasIndex(r => new { r.OwnerId, r.ProjectId, r.JobId }).HasDatabaseName("ix_generation_alternatives_v3_owner_project_job");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_generation_alternatives_v3_users_owner_id");
        b.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_generation_alternatives_v3_projects_project_id");
    }
}

internal sealed class GenerationOutcomeV3RecordConfiguration : IEntityTypeConfiguration<GenerationOutcomeV3Record>
{
    public void Configure(EntityTypeBuilder<GenerationOutcomeV3Record> b)
    {
        b.ToTable("generation_outcomes_v3");
        b.HasIndex(r => r.ProjectId).HasDatabaseName("ix_generation_outcomes_v3_project_id");
        b.HasKey(r => r.JobId).HasName("pk_generation_outcomes_v3");
        b.Property(r => r.JobId).HasColumnName("job_id").ValueGeneratedNever();
        b.Property(r => r.OwnerId).HasColumnName("owner_id").IsRequired();
        b.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        b.Property(r => r.ContractVersion).HasColumnName("contract_version").HasMaxLength(64).IsRequired();
        b.Property(r => r.EngineVersion).HasColumnName("engine_version").HasMaxLength(32).IsRequired();
        b.Property(r => r.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(r => r.ReasonCode).HasColumnName("reason_code").HasMaxLength(64);
        b.Property(r => r.ReasonCategory).HasColumnName("reason_category").HasMaxLength(32).IsRequired();
        b.Property(r => r.CustomerMessage).HasColumnName("customer_message").HasMaxLength(500).IsRequired();
        b.Property(r => r.FeasibleDistinctConcepts).HasColumnName("feasible_distinct_concepts").IsRequired();
        b.Property(r => r.EvidenceStatus).HasColumnName("evidence_status").HasMaxLength(32);
        b.Property(r => r.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        b.Property(r => r.PayloadJson).HasColumnName("payload_json").HasColumnType("json").IsRequired();
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.HasIndex(r => new { r.OwnerId, r.ProjectId }).HasDatabaseName("ix_generation_outcomes_v3_owner_project");
        b.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_generation_outcomes_v3_users_owner_id");
        b.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_generation_outcomes_v3_projects_project_id");
    }
}
