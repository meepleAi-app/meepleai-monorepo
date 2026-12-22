using System.Text.Json;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Api.Infrastructure.Configurations.SharedGameCatalog;

/// <summary>
/// EF configuration for <see cref="MechanicClaimEntity"/>.
/// </summary>
internal sealed class MechanicClaimEntityConfiguration : IEntityTypeConfiguration<MechanicClaimEntity>
{
    public void Configure(EntityTypeBuilder<MechanicClaimEntity> builder)
    {
        builder.ToTable("mechanic_claims", t =>
        {
            t.HasCheckConstraint(
                "ck_mechanic_claims_status_range",
                "status BETWEEN 0 AND 2");

            // #2974: MechanicSection has 9 values (0-8). Keep in sync with the enum
            // (MechanicSectionRangeConstraintTests guards against drift).
            t.HasCheckConstraint(
                "ck_mechanic_claims_section_range",
                "section BETWEEN 0 AND 8");

            t.HasCheckConstraint(
                "ck_mechanic_claims_display_order_non_negative",
                "display_order >= 0");

            // A rejected claim must have a rejection note; an approved claim has reviewer+timestamp.
            t.HasCheckConstraint(
                "ck_mechanic_claims_rejection_note_when_rejected",
                "status <> 2 OR rejection_note IS NOT NULL");

            t.HasCheckConstraint("ck_mechanic_claims_kind_range", "kind BETWEEN 0 AND 3");
            t.HasCheckConstraint("ck_mechanic_claims_priority_range", "priority BETWEEN 0 AND 3");
        });

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Id).HasColumnName("id").IsRequired();
        builder.Property(c => c.AnalysisId).HasColumnName("analysis_id").IsRequired();
        builder.Property(c => c.Section).HasColumnName("section").IsRequired();

        builder.Property(c => c.Text)
            .HasColumnName("text")
            .HasColumnType("text")
            .IsRequired();

        builder.Property(c => c.DisplayOrder).HasColumnName("display_order").IsRequired();
        builder.Property(c => c.Status).HasColumnName("status").HasDefaultValue(0).IsRequired();
        builder.Property(c => c.ReviewedBy).HasColumnName("reviewed_by");
        builder.Property(c => c.ReviewedAt).HasColumnName("reviewed_at");

        builder.Property(c => c.RejectionNote)
            .HasColumnName("rejection_note")
            .HasMaxLength(2000);

        builder.Property(c => c.ReviewNote)
            .HasColumnName("review_note")
            .HasMaxLength(2000);

        var validationsConverter = new ValueConverter<List<MechanicClaimValidation>?, string?>(
            v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => v == null ? null : JsonSerializer.Deserialize<List<MechanicClaimValidation>>(v, (JsonSerializerOptions?)null));

        builder.Property(c => c.Validations)
            .HasColumnName("validations")
            .HasColumnType("jsonb")
            .HasConversion(validationsConverter);

        builder.Property(c => c.Kind).HasColumnName("kind").HasDefaultValue(0).IsRequired();
        builder.Property(c => c.Priority).HasColumnName("priority").HasDefaultValue(0).IsRequired();

        // No value comparer for the jsonb columns below: the repository rewrites the whole
        // entity in Update (same reasoning as Validations).
        var overridesConverter = new ValueConverter<List<Guid>?, string?>(
            v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => v == null ? null : JsonSerializer.Deserialize<List<Guid>>(v, (JsonSerializerOptions?)null));
        builder.Property(c => c.Overrides)
            .HasColumnName("overrides")
            .HasColumnType("jsonb")
            .HasConversion(overridesConverter);

        var triggerConverter = new ValueConverter<MechanicTrigger?, string?>(
            v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => v == null ? null : JsonSerializer.Deserialize<MechanicTrigger>(v, (JsonSerializerOptions?)null));
        builder.Property(c => c.Trigger)
            .HasColumnName("trigger")
            .HasColumnType("jsonb")
            .HasConversion(triggerConverter);

        builder.HasIndex(c => new { c.AnalysisId, c.Kind }).HasDatabaseName("ix_mechanic_claims_analysis_kind");

        builder.HasIndex(c => c.AnalysisId).HasDatabaseName("ix_mechanic_claims_analysis_id");
        builder.HasIndex(c => new { c.AnalysisId, c.Section, c.DisplayOrder })
            .HasDatabaseName("ix_mechanic_claims_analysis_section_order");
        builder.HasIndex(c => c.Status).HasDatabaseName("ix_mechanic_claims_status");

        builder.HasMany(c => c.Citations)
            .WithOne(ci => ci.Claim)
            .HasForeignKey(ci => ci.ClaimId)
            .OnDelete(DeleteBehavior.Cascade);

        // #5515: SET NULL — il claim resta, senza l'admin revisore.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.ReviewedBy)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
