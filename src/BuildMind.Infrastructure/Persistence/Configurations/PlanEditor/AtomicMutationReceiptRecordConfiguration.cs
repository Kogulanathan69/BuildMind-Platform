using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MySql.EntityFrameworkCore.Extensions;

namespace BuildMind.Infrastructure.Persistence.Configurations.PlanEditor;

internal sealed class AtomicMutationReceiptRecordConfiguration
    : IEntityTypeConfiguration<AtomicMutationReceiptRecord>
{
    public void Configure(
        EntityTypeBuilder<AtomicMutationReceiptRecord> builder)
    {
        builder.ToTable("atomic_plan_mutation_receipts", table =>
        {
            table.HasCheckConstraint(
                "ck_atomic_receipts_auth_version",
                "authorization_version > 0");

            table.HasCheckConstraint(
                "ck_atomic_receipts_fingerprint_version",
                "fingerprint_profile_version > 0");

            table.HasCheckConstraint(
                "ck_atomic_receipts_fingerprint_size",
                "OCTET_LENGTH(fingerprint) = 32");

            table.HasCheckConstraint(
                "ck_atomic_receipts_payload_version",
                "outcome_payload_version > 0");

            table.HasCheckConstraint(
                "ck_atomic_receipts_payload_json",
                "JSON_VALID(outcome_payload_json) = 1");

            table.HasCheckConstraint(
                "ck_atomic_receipts_operation",
                "BINARY operation IN ('CandidateCreate', " +
                "'CandidateApply', 'CandidateReject', " +
                "'CandidateExpire', 'PlanRevisionAppend', " +
                "'FinalPlanConfirmation')");
        });

        builder.HasKey(r => new
        {
            r.ProjectId,
            r.PlanId,
            r.OperationId
        }).HasName("pk_atomic_plan_mutation_receipts");

        builder.Property(r => r.ProjectId)
            .HasColumnName("project_id")
            .ValueGeneratedNever();

        builder.Property(r => r.PlanId)
            .HasColumnName("plan_id")
            .ValueGeneratedNever();

        builder.Property(r => r.OperationId)
            .HasColumnName("operation_id")
            .ValueGeneratedNever();

        builder.Property(r => r.Operation)
            .HasColumnName("operation")
            .HasConversion<string>()
            .HasMaxLength(32);

        builder.Property(r => r.FingerprintProfileVersion)
            .HasColumnName("fingerprint_profile_version");

        builder.Property(r => r.Fingerprint)
            .HasColumnName("fingerprint")
            .HasColumnType("varbinary(32)")
            .HasConversion<PlanGeometryHashConverter>();

        builder.Property(r => r.AuthenticatedActorId)
            .HasColumnName("authenticated_actor_id");

        builder.Property(r => r.AuthorizationVersion)
            .HasColumnName("authorization_version");

        builder.Property(r => r.DurableOutcomeId)
            .HasColumnName("durable_outcome_id");

        builder.Property(r => r.OutcomePayloadVersion)
            .HasColumnName("outcome_payload_version");

        builder.Property(r => r.OutcomePayloadJson)
            .HasColumnName("outcome_payload_json")
            .HasColumnType("longtext")
            .ForMySQLHasCharset("utf8mb4");

        builder.Property(r => r.RecordedAtUtc)
            .HasColumnName("recorded_at_utc");

        builder.HasOne<PlanRecord>()
            .WithMany()
            .HasForeignKey(r => new
            {
                r.ProjectId,
                r.PlanId
            })
            .HasConstraintName("fk_atomic_receipts_plans")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => new
        {
            r.ProjectId,
            r.PlanId,
            r.DurableOutcomeId
        }).HasDatabaseName("ix_atomic_receipts_outcome");
    }
}
