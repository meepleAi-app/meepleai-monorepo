using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserNotifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations.UserNotifications;

/// <summary>
/// EF Core configuration for NotificationEntity.
/// Configures table mapping, indexes, and constraints.
/// </summary>
internal class NotificationEntityConfiguration : IEntityTypeConfiguration<NotificationEntity>
{
    public void Configure(EntityTypeBuilder<NotificationEntity> builder)
    {
        builder.ToTable("notifications");
        builder.HasKey(e => e.Id);

        // Column mappings (explicit for clarity)
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(e => e.Type).HasColumnName("type").HasMaxLength(50).IsRequired();
        builder.Property(e => e.Severity).HasColumnName("severity").HasMaxLength(20).IsRequired();
        builder.Property(e => e.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        builder.Property(e => e.Message).HasColumnName("message").IsRequired();
        builder.Property(e => e.Link).HasColumnName("link").HasMaxLength(500);
        builder.Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        builder.Property(e => e.IsRead).HasColumnName("is_read").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.ReadAt).HasColumnName("read_at");
        builder.Property(e => e.CorrelationId).HasColumnName("correlation_id");
        builder.Property(e => e.SourceEventId).HasColumnName("source_event_id");

        // CorrelationId index for cross-channel tracking
        builder.HasIndex(e => e.CorrelationId)
            .HasDatabaseName("IX_notifications_correlation_id")
            .HasFilter("correlation_id IS NOT NULL");

        // Issue #1937 / CF-1: composite UNIQUE (user_id, source_event_id) — partial (only when not null).
        // Guards against duplicate notifications when an event handler is re-dispatched
        // (rolled-back outer tx in #1535, MediatR transient retry, hand-replay).
        // Composite scope (vs single-column UNIQUE on source_event_id) because a single domain event
        // can legitimately fan out to multiple users — e.g. SharedGameSubmittedForApprovalEvent →
        // 1 Notification per admin. The (user_id, source_event_id) pair preserves cross-user fan-out
        // while still blocking same-user re-dispatch from a retried/rolled-back handler.
        builder.HasIndex(e => new { e.UserId, e.SourceEventId })
            .IsUnique()
            .HasDatabaseName("UX_notifications_user_source_event_id")
            .HasFilter("source_event_id IS NOT NULL");

        // Critical indexes for notification queries (Issue #2053 code review)
        // Primary query: get user notifications ordered by creation date
        builder.HasIndex(e => new { e.UserId, e.CreatedAt })
            .HasDatabaseName("IX_notifications_user_id_created_at")
            .IsDescending(false, true); // user_id ASC, created_at DESC

        // Unread notifications query optimization
        builder.HasIndex(e => new { e.UserId, e.IsRead, e.CreatedAt })
            .HasDatabaseName("IX_notifications_user_id_is_read_created_at")
            .HasFilter("is_read = false"); // Partial index for unread only

        // Unread count query optimization
        builder.HasIndex(e => new { e.UserId, e.IsRead })
            .HasDatabaseName("IX_notifications_user_id_is_read");

        // #5515: CASCADE — le notifiche dell'utente se ne vanno con l'account. Un destinatario che non è un utente lo
        // salta prima NotificationRepository (NotificationRecipients): molti scrittori prendono l'id da righe salvate
        // altrove, e senza il controllo la chiave farebbe fallire il loro salvataggio.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
