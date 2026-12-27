using ControlHome.Domain.Automations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControlHome.Infrastructure.Persistence.Configurations;

// Definitions are JSON documents that name endpoints, capabilities and attributes. There are no foreign keys to devices: a
// removed device leaves the automation as it is, and its page shows what is missing.

internal sealed class SceneConfiguration : IEntityTypeConfiguration<Scene>
{
    public void Configure(EntityTypeBuilder<Scene> builder)
    {
        builder.ToTable("Scene");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Name).HasMaxLength(AutomationLimits.NameMaxLength).IsRequired();
        builder.Property(s => s.CommandsJson).HasColumnType("json").IsRequired();
        builder.Property(s => s.ApprovedCommandsJson).HasColumnType("json").IsRequired();
        builder.Property(s => s.Version).IsConcurrencyToken();
        builder.Property(s => s.CreatedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.Property(s => s.UpdatedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
    }
}

internal sealed class AutomationRuleConfiguration : IEntityTypeConfiguration<AutomationRule>
{
    public void Configure(EntityTypeBuilder<AutomationRule> builder)
    {
        builder.ToTable("Automation");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Name).HasMaxLength(AutomationLimits.NameMaxLength).IsRequired();
        builder.Property(a => a.DisabledReason).HasMaxLength(AutomationLimits.CodeMaxLength);
        builder.Property(a => a.DefinitionJson).HasColumnType("json").IsRequired();
        builder.Property(a => a.ApprovedCommandsJson).HasColumnType("json").IsRequired();
        builder.Property(a => a.Version).IsConcurrencyToken();
        builder.Property(a => a.CreatedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.Property(a => a.UpdatedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
    }
}

internal sealed class AutomationRunConfiguration : IEntityTypeConfiguration<AutomationRun>
{
    public void Configure(EntityTypeBuilder<AutomationRun> builder)
    {
        builder.ToTable("AutomationRun");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Status).HasMaxLength(AutomationLimits.StatusMaxLength).IsRequired();
        builder.Property(r => r.Code).HasMaxLength(AutomationLimits.CodeMaxLength);
        builder.Property(r => r.StartedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.Property(r => r.FinishedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.Property(r => r.TraceJson).HasColumnType("json").IsRequired();
        builder.HasOne<AutomationRule>().WithMany().HasForeignKey(r => r.AutomationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(r => new { r.AutomationId, r.StartedAtUtc }).IsDescending(false, true);
    }
}
