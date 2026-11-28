using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildMind.Infrastructure.Persistence.Configurations.Identity;

internal sealed class EmailOtpRecordConfiguration : IEntityTypeConfiguration<EmailOtpRecord>
{
    public void Configure(EntityTypeBuilder<EmailOtpRecord> builder)
    {
        builder.ToTable("email_otp_challenges");
        builder.HasKey(x => x.UserId).HasName("pk_email_otp_challenges");
        builder.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
        builder.Property(x => x.ChallengeId).HasColumnName("challenge_id").IsRequired();
        builder.Property(x => x.ProtectedCode).HasColumnName("protected_code").HasColumnType("char(64)").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc").IsRequired();
        builder.Property(x => x.ConsumedAtUtc).HasColumnName("consumed_at_utc");
        builder.Property(x => x.FailedAttempts).HasColumnName("failed_attempts").IsRequired();
        builder.Property(x => x.WindowFailedAttempts).HasColumnName("window_failed_attempts").IsRequired();
        builder.Property(x => x.ResendCount).HasColumnName("resend_count").IsRequired();
        builder.Property(x => x.WindowStartedAtUtc).HasColumnName("window_started_at_utc").IsRequired();
        builder.Property(x => x.NextSendAtUtc).HasColumnName("next_send_at_utc").IsRequired();
        builder.HasIndex(x => x.ChallengeId).IsUnique().HasDatabaseName("ux_email_otp_challenge_id");
        builder.HasOne<UserRecord>().WithOne().HasForeignKey<EmailOtpRecord>(x => x.UserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_email_otp_users_user_id");
    }
}
