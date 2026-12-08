using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Survey;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildMind.Infrastructure.Persistence.Configurations.Survey;

internal sealed class SurveyRecordConfiguration : IEntityTypeConfiguration<SurveyRecord>
{
    public void Configure(EntityTypeBuilder<SurveyRecord> builder)
    {
        builder.ToTable("surveys");
        builder.HasKey(s => s.Id).HasName("pk_surveys");
        builder.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(s => s.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(s => s.UploadedBy).HasColumnName("uploaded_by").IsRequired();
        builder.Property(s => s.StorageId).HasColumnName("storage_id").IsRequired();
        builder.Property(s => s.OriginalFileName).HasColumnName("original_file_name")
            .HasMaxLength(SurveyRecord.FileNameMaxLength).IsRequired();
        builder.Property(s => s.MediaType).HasColumnName("media_type")
            .HasMaxLength(SurveyRecord.MediaTypeMaxLength).IsRequired();
        builder.Property(s => s.ByteLength).HasColumnName("byte_length").IsRequired();
        builder.Property(s => s.Sha256Hash).HasColumnName("sha256_hash").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(s => s.UploadedAtUtc).HasColumnName("uploaded_at_utc").IsRequired();
        builder.Property(s => s.Status).HasColumnName("status").HasMaxLength(SurveyRecord.StatusMaxLength).IsRequired();
        // UpdateAsync is a compare-and-set on this column.
        builder.Property(s => s.StateVersion).HasColumnName("state_version").IsRequired().IsConcurrencyToken();
        builder.Property(s => s.CompletedAtUtc).HasColumnName("completed_at_utc");
        builder.Property(s => s.FailureCode).HasColumnName("failure_code").HasMaxLength(SurveyRecord.FailureCodeMaxLength);
        builder.Property(s => s.FailedAtUtc).HasColumnName("failed_at_utc");

        builder.HasOne<ProjectRecord>().WithMany().HasForeignKey(s => s.ProjectId)
            .HasConstraintName("fk_surveys_projects_project_id").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserRecord>().WithMany().HasForeignKey(s => s.UploadedBy)
            .HasConstraintName("fk_surveys_users_uploaded_by").OnDelete(DeleteBehavior.Restrict);

        builder.Property(s => s.ProcessingLeaseUntilUtc).HasColumnName("processing_lease_until_utc");
        builder.Property(s => s.ProcessingAttempts).HasColumnName("processing_attempts").HasDefaultValue(0).IsRequired();
        builder.HasIndex(s => new { s.Status, s.ProcessingLeaseUntilUtc }).HasDatabaseName("ix_surveys_status_lease");

        builder.HasIndex(s => s.StorageId).IsUnique().HasDatabaseName("ux_surveys_storage_id");
        builder.HasIndex(s => s.UploadedBy).HasDatabaseName("ix_surveys_uploaded_by");
        builder.HasIndex(s => new { s.ProjectId, s.UploadedAtUtc }).HasDatabaseName("ix_surveys_project_id_uploaded_at_utc");
    }
}

internal sealed class SurveyExtractionReviewRecordConfiguration : IEntityTypeConfiguration<SurveyExtractionReviewRecord>
{
    public void Configure(EntityTypeBuilder<SurveyExtractionReviewRecord> builder)
    {
        builder.ToTable("survey_extraction_reviews");
        builder.HasKey(r => r.ReviewId).HasName("pk_survey_extraction_reviews");
        builder.Property(r => r.ReviewId).HasColumnName("review_id").ValueGeneratedNever();
        builder.Property(r => r.ExtractionId).HasColumnName("extraction_id").IsRequired();
        builder.Property(r => r.SurveyId).HasColumnName("survey_id").IsRequired();
        builder.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(r => r.Version).HasColumnName("version").IsRequired();
        builder.Property(r => r.ReviewedBy).HasColumnName("reviewed_by").IsRequired();
        builder.Property(r => r.DecisionsJson).HasColumnName("decisions_json").HasColumnType("mediumtext").IsRequired();
        builder.Property(r => r.Note).HasColumnName("note").HasMaxLength(1000);
        builder.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.HasOne<SurveyExtractionRecord>().WithMany().HasForeignKey(r => r.ExtractionId)
            .HasConstraintName("fk_survey_extraction_reviews_extractions").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId)
            .HasConstraintName("fk_survey_extraction_reviews_projects").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.ReviewedBy)
            .HasConstraintName("fk_survey_extraction_reviews_users").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.ExtractionId, r.Version }).IsUnique().HasDatabaseName("ux_survey_extraction_reviews_version");
        builder.HasIndex(r => r.ProjectId).HasDatabaseName("ix_survey_extraction_reviews_project_id");
        builder.HasIndex(r => r.ReviewedBy).HasDatabaseName("ix_survey_extraction_reviews_reviewed_by");
    }
}

internal sealed class ProjectLocationPinRecordConfiguration : IEntityTypeConfiguration<ProjectLocationPinRecord>
{
    public void Configure(EntityTypeBuilder<ProjectLocationPinRecord> builder)
    {
        builder.ToTable("project_location_pins");
        builder.HasKey(r => r.ProjectId).HasName("pk_project_location_pins");
        builder.Property(r => r.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        builder.Property(r => r.Latitude).HasColumnName("latitude").IsRequired();
        builder.Property(r => r.Longitude).HasColumnName("longitude").IsRequired();
        builder.Property(r => r.LocalityName).HasColumnName("locality_name").HasMaxLength(200).IsRequired();
        builder.Property(r => r.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
        builder.Property(r => r.UpdatedBy).HasColumnName("updated_by").IsRequired();
        builder.Property(r => r.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        builder.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId)
            .HasConstraintName("fk_project_location_pins_projects").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.UpdatedBy)
            .HasConstraintName("fk_project_location_pins_users").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.UpdatedBy).HasDatabaseName("ix_project_location_pins_updated_by");
    }
}

internal sealed class SurveyBoundaryDraftRecordConfiguration : IEntityTypeConfiguration<SurveyBoundaryDraftRecord>
{
    public void Configure(EntityTypeBuilder<SurveyBoundaryDraftRecord> builder)
    {
        builder.ToTable("survey_boundary_drafts");
        builder.HasKey(r => r.SurveyId).HasName("pk_survey_boundary_drafts");
        builder.Property(r => r.SurveyId).HasColumnName("survey_id").ValueGeneratedNever();
        builder.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(r => r.ExtractionId).HasColumnName("extraction_id").IsRequired();
        builder.Property(r => r.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
        builder.Property(r => r.Status).HasColumnName("status").HasMaxLength(12).IsRequired();
        builder.Property(r => r.DraftJson).HasColumnName("draft_json").HasColumnType("text").IsRequired();
        builder.Property(r => r.UpdatedBy).HasColumnName("updated_by").IsRequired();
        builder.Property(r => r.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        builder.HasOne<SurveyRecord>().WithMany().HasForeignKey(r => r.SurveyId)
            .HasConstraintName("fk_survey_boundary_drafts_surveys").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SurveyExtractionRecord>().WithMany().HasForeignKey(r => r.ExtractionId)
            .HasConstraintName("fk_survey_boundary_drafts_extractions").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId)
            .HasConstraintName("fk_survey_boundary_drafts_projects").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.UpdatedBy)
            .HasConstraintName("fk_survey_boundary_drafts_users").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.ProjectId).HasDatabaseName("ix_survey_boundary_drafts_project_id");
        builder.HasIndex(r => r.ExtractionId).HasDatabaseName("ix_survey_boundary_drafts_extraction_id");
        builder.HasIndex(r => r.UpdatedBy).HasDatabaseName("ix_survey_boundary_drafts_updated_by");
    }
}

internal sealed class SurveyFieldReviewRecordConfiguration : IEntityTypeConfiguration<SurveyFieldReviewRecord>
{
    public void Configure(EntityTypeBuilder<SurveyFieldReviewRecord> builder)
    {
        builder.ToTable("survey_field_reviews");
        builder.HasKey(r => r.ReviewId).HasName("pk_survey_field_reviews");
        builder.Property(r => r.ReviewId).HasColumnName("review_id").ValueGeneratedNever();
        builder.Property(r => r.ExtractionId).HasColumnName("extraction_id").IsRequired();
        builder.Property(r => r.SurveyId).HasColumnName("survey_id").IsRequired();
        builder.Property(r => r.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(r => r.Version).HasColumnName("version").IsRequired();
        builder.Property(r => r.ReviewedBy).HasColumnName("reviewed_by").IsRequired();
        builder.Property(r => r.FieldsJson).HasColumnName("fields_json").HasColumnType("mediumtext").IsRequired();
        builder.Property(r => r.LocationOutcome).HasColumnName("location_outcome").HasMaxLength(24);
        builder.Property(r => r.LocationExplanation).HasColumnName("location_explanation").HasMaxLength(500);
        builder.Property(r => r.Note).HasColumnName("note").HasMaxLength(1000);
        builder.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.HasOne<SurveyExtractionRecord>().WithMany().HasForeignKey(r => r.ExtractionId)
            .HasConstraintName("fk_survey_field_reviews_extractions").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProjectRecord>().WithMany().HasForeignKey(r => r.ProjectId)
            .HasConstraintName("fk_survey_field_reviews_projects").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserRecord>().WithMany().HasForeignKey(r => r.ReviewedBy)
            .HasConstraintName("fk_survey_field_reviews_users").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.SurveyId, r.Version }).IsUnique().HasDatabaseName("ux_survey_field_reviews_version");
        builder.HasIndex(r => r.ExtractionId).HasDatabaseName("ix_survey_field_reviews_extraction_id");
        builder.HasIndex(r => r.ProjectId).HasDatabaseName("ix_survey_field_reviews_project_id");
        builder.HasIndex(r => r.ReviewedBy).HasDatabaseName("ix_survey_field_reviews_reviewed_by");
    }
}

internal sealed class SurveyExtractionRecordConfiguration : IEntityTypeConfiguration<SurveyExtractionRecord>
{
    public void Configure(EntityTypeBuilder<SurveyExtractionRecord> builder)
    {
        builder.ToTable("survey_extractions");
        builder.HasKey(e => e.ExtractionId).HasName("pk_survey_extractions");
        builder.Property(e => e.ExtractionId).HasColumnName("extraction_id").ValueGeneratedNever();
        builder.Property(e => e.SurveyId).HasColumnName("survey_id").IsRequired();
        builder.Property(e => e.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(e => e.Outcome).HasColumnName("outcome").HasMaxLength(16).IsRequired();
        builder.Property(e => e.Method).HasColumnName("method").HasMaxLength(16).IsRequired();
        builder.Property(e => e.ResultJson).HasColumnName("result_json").HasColumnType("mediumtext").IsRequired();
        builder.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.HasOne<SurveyRecord>().WithMany().HasForeignKey(e => e.SurveyId)
            .HasConstraintName("fk_survey_extractions_surveys").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProjectRecord>().WithMany().HasForeignKey(e => e.ProjectId)
            .HasConstraintName("fk_survey_extractions_projects_project_id").OnDelete(DeleteBehavior.Restrict);
        // One published extraction per survey: publication is idempotent and a stale claimer cannot add a second.
        builder.HasIndex(e => e.SurveyId).IsUnique().HasDatabaseName("ux_survey_extractions_survey_id");
        builder.HasIndex(e => e.ProjectId).HasDatabaseName("ix_survey_extractions_project_id");
    }
}
