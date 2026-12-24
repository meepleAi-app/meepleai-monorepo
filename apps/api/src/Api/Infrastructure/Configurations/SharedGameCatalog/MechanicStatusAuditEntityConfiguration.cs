using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.Configurations.SharedGameCatalog;

/// <summary>
/// EF configuration for <see cref="MechanicStatusAuditEntity"/> (ADR-051 T6 audit trail).
/// Append-only; rows are written by the repository in the same transaction as the analysis update.
/// </summary>
internal sealed class MechanicStatusAuditEntityConfiguration : IEntityTypeConfiguration<MechanicStatusAuditEntity>
{
    public void Configure(EntityTypeBuilder<MechanicStatusAuditEntity> builder)
    {
        builder.ToTable("mechanic_status_audit", t =>
        {
            t.HasCheckConstraint(
                "ck_mechanic_status_audit_status_range",
                // PartiallyExtracted=4 was added in M1.2 (T22 salvage path); the upper bound must
                // match `MechanicAnalysisStatus` to allow checkpoints that flip Draft→PartiallyExtracted.
                "from_status BETWEEN 0 AND 4 AND to_status BETWEEN 0 AND 4");

            t.HasCheckConstraint(
                "ck_mechanic_status_audit_distinct_states",
                "from_status <> to_status");
        });

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Id).HasColumnName("id").IsRequired();
        builder.Property(a => a.AnalysisId).HasColumnName("analysis_id").IsRequired();
        builder.Property(a => a.FromStatus).HasColumnName("from_status").IsRequired();
        builder.Property(a => a.ToStatus).HasColumnName("to_status").IsRequired();
        builder.Property(a => a.ActorId).HasColumnName("actor_id");

        builder.Property(a => a.Note)
            .HasColumnName("note")
            .HasMaxLength(2000);

        builder.Property(a => a.OccurredAt).HasColumnName("occurred_at").IsRequired();

        builder.HasIndex(a => a.AnalysisId).HasDatabaseName("ix_mechanic_status_audit_analysis_id");
        builder.HasIndex(a => new { a.AnalysisId, a.OccurredAt })
            .HasDatabaseName("ix_mechanic_status_audit_analysis_time");

        builder.HasOne(a => a.Analysis)
            .WithMany()
            .HasForeignKey(a => a.AnalysisId)
            .OnDelete(DeleteBehavior.Cascade);

        // #5515: SET NULL — la traccia resta, senza l'admin che ha cancellato l'account. NULL è anche il sistema
        // (decisione D3): le transizioni automatiche non hanno un attore.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(a => a.ActorId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
