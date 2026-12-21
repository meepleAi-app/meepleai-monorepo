using Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations;

// CONFIG-01: System configurations
internal class SystemConfigurationEntityConfiguration : IEntityTypeConfiguration<SystemConfigurationEntity>
{
    public void Configure(EntityTypeBuilder<SystemConfigurationEntity> builder)
    {
        builder.ToTable("system_configurations");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasMaxLength(64);
        builder.Property(e => e.Key).IsRequired().HasMaxLength(500);
        builder.Property(e => e.Value).IsRequired();
        builder.Property(e => e.ValueType).IsRequired().HasMaxLength(50);
        builder.Property(e => e.Description).HasMaxLength(1000);
        builder.Property(e => e.Category).IsRequired().HasMaxLength(100);
        builder.Property(e => e.IsActive).IsRequired().HasDefaultValue(true);
        builder.Property(e => e.RequiresRestart).IsRequired();
        builder.Property(e => e.Environment).IsRequired().HasMaxLength(50);
        builder.Property(e => e.Version).IsRequired();
        builder.Property(e => e.PreviousValue);
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.UpdatedAt).IsRequired();
        builder.Property(e => e.CreatedByUserId).IsRequired(false).HasMaxLength(64); // #5369: l'account dell'autore si può cancellare
        builder.Property(e => e.UpdatedByUserId).HasMaxLength(64);
        builder.Property(e => e.LastToggledAt);

        // Auth security fixes (hotfix 2026-05-06): single-use bootstrap-admin marker (C5 fix)
        builder.Property(e => e.BootstrapAdminCreated).IsRequired().HasDefaultValue(false);
        builder.Property(e => e.BootstrapAdminCreatedAt);

        // Relationships
        // #5369: SET NULL — la configurazione resta, senza l'admin che l'ha scritta.
        builder.HasOne(e => e.CreatedBy)
            .WithMany()
            .HasForeignKey(e => e.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(e => e.UpdatedBy)
            .WithMany()
            .HasForeignKey(e => e.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // Indexes for performance
        builder.HasIndex(e => new { e.Key, e.Environment }).IsUnique();
        builder.HasIndex(e => e.Category);
        builder.HasIndex(e => e.IsActive);
        builder.HasIndex(e => e.Environment);
        builder.HasIndex(e => e.UpdatedAt);
    }
}
