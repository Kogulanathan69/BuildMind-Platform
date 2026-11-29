using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildMind.Infrastructure.Persistence.Configurations.Administration;

internal sealed class SubscriptionEntitlementRecordConfiguration : IEntityTypeConfiguration<SubscriptionEntitlementRecord>
{
    public void Configure(EntityTypeBuilder<SubscriptionEntitlementRecord> builder)
    {
        builder.ToTable("subscription_entitlements");
        builder.HasKey(e => e.Id).HasName("pk_subscription_entitlements");
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(e => e.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(e => e.PlanCode).HasColumnName("plan_code").HasMaxLength(SubscriptionEntitlementRecord.PlanCodeMaxLength).IsRequired();
        builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(SubscriptionEntitlementRecord.StatusMaxLength).IsRequired();
        builder.Property(e => e.RemainingReportCredits).HasColumnName("remaining_report_credits");
        builder.Property(e => e.ValidFromUtc).HasColumnName("valid_from_utc").IsRequired();
        builder.Property(e => e.ExpiresAtUtc).HasColumnName("expires_at_utc");
        builder.Property(e => e.PaymentReference).HasColumnName("payment_reference").HasMaxLength(SubscriptionEntitlementRecord.PaymentRefMaxLength).IsRequired();
        builder.Property(e => e.GrantedByActorId).HasColumnName("granted_by_actor_id");
        builder.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        builder.Property(e => e.RowVersion).HasColumnName("row_version").HasColumnType("bigint").HasDefaultValue(1L).IsRequired();

        builder.HasOne<UserRecord>().WithMany().HasForeignKey(e => e.UserId)
            .HasConstraintName("fk_subscription_entitlements_users_user_id").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.UserId, e.PaymentReference }).IsUnique()
            .HasDatabaseName("ux_subscription_entitlements_user_payment_ref");
        builder.HasIndex(e => new { e.UserId, e.Status })
            .HasDatabaseName("ix_subscription_entitlements_user_status");
    }
}
