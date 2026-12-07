using BuildMind.Infrastructure.Persistence.Records.RegulationV3;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BuildMind.Infrastructure.Persistence.Configurations.RegulationV3;

internal sealed class RegulationRuleVersionRecordConfiguration : IEntityTypeConfiguration<RegulationRuleVersionRecord>
{
    public void Configure(EntityTypeBuilder<RegulationRuleVersionRecord> b)
    {
        b.ToTable("regulation_rule_versions");
        b.HasIndex(r => r.CreatedBy).HasDatabaseName("ix_regulation_rule_versions_created_by");
        b.HasKey(r => r.Id).HasName("pk_regulation_rule_versions");
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(r => r.RuleId).HasColumnName("rule_id").HasMaxLength(100).IsRequired();
        b.Property(r => r.Version).HasColumnName("version").IsRequired();
        b.Property(r => r.Category).HasColumnName("category").HasMaxLength(48).IsRequired();
        b.Property(r => r.PayloadJson).HasColumnName("payload_json").HasColumnType("mediumtext").IsRequired();
        b.Property(r => r.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(71).IsRequired();
        b.Property(r => r.Synthetic).HasColumnName("synthetic").IsRequired();
        b.Property(r => r.Publication).HasColumnName("publication").HasMaxLength(16).IsRequired();
        b.Property(r => r.EffectiveFrom).HasColumnName("effective_from").HasColumnType("date")
            .HasConversion(d => d.ToDateTime(TimeOnly.MinValue), dt => DateOnly.FromDateTime(dt)).IsRequired();
        b.Property(r => r.EffectiveTo).HasColumnName("effective_to").HasColumnType("date")
            .HasConversion(d => d.HasValue ? d.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                           dt => dt.HasValue ? DateOnly.FromDateTime(dt.Value) : (DateOnly?)null);
        b.Property(r => r.ReviewerId).HasColumnName("reviewer_id").HasMaxLength(120).IsRequired();
        b.Property(r => r.ReviewedOn).HasColumnName("reviewed_on").HasColumnType("date")
            .HasConversion(d => d.ToDateTime(TimeOnly.MinValue), dt => DateOnly.FromDateTime(dt)).IsRequired();
        b.Property(r => r.CreatedBy).HasColumnName("created_by").IsRequired();
        b.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        b.Property(r => r.RowVersion).HasColumnName("row_version").IsConcurrencyToken().IsRequired();
        b.HasIndex(r => new { r.RuleId, r.Version }).IsUnique().HasDatabaseName("ux_regulation_rule_versions_rule_version");
        b.HasIndex(r => r.Publication).HasDatabaseName("ix_regulation_rule_versions_publication");
        b.HasOne<Records.UserRecord>().WithMany().HasForeignKey(r => r.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_regulation_rule_versions_users_created_by");
    }
}

internal sealed class RegulationRulePublicationEventRecordConfiguration : IEntityTypeConfiguration<RegulationRulePublicationEventRecord>
{
    public void Configure(EntityTypeBuilder<RegulationRulePublicationEventRecord> b)
    {
        b.ToTable("regulation_rule_publication_events");
        b.HasKey(e => e.Id).HasName("pk_regulation_rule_publication_events");
        b.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(e => e.RuleVersionId).HasColumnName("rule_version_id").IsRequired();
        b.Property(e => e.Action).HasColumnName("action").HasMaxLength(16).IsRequired();
        b.Property(e => e.Actor).HasColumnName("actor").IsRequired();
        b.Property(e => e.AtUtc).HasColumnName("at_utc").IsRequired();
        b.Property(e => e.Note).HasColumnName("note").HasMaxLength(500);
        b.HasIndex(e => e.RuleVersionId).HasDatabaseName("ix_regulation_rule_publication_events_rule_version");
        b.HasOne<RegulationRuleVersionRecord>().WithMany().HasForeignKey(e => e.RuleVersionId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_regulation_rule_publication_events_rule_versions");
    }
}
