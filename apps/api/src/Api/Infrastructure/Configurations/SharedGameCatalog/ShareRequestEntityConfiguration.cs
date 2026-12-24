using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.Configurations.SharedGameCatalog;

/// <summary>
/// Entity Framework configuration for ShareRequest entity.
/// Issue #2724: CreateShareRequest Command infrastructure.
/// </summary>
internal sealed class ShareRequestEntityConfiguration : IEntityTypeConfiguration<ShareRequestEntity>
{
    public void Configure(EntityTypeBuilder<ShareRequestEntity> builder)
    {
        builder.ToTable("share_requests");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.Id)
            .HasColumnName("id")
            .IsRequired();

        builder.Property(e => e.UserId)
            .HasColumnName("user_id")
            .IsRequired();

        // #5074: null for a NewGameProposal, which has no shared game yet (SourcePrivateGameId names the game).
        builder.Property(e => e.SourceGameId)
            .HasColumnName("source_game_id")
            .IsRequired(false);

        builder.Property(e => e.TargetSharedGameId)
            .HasColumnName("target_shared_game_id");

        builder.Property(e => e.Status)
            .HasColumnName("status")
            .IsRequired();

        builder.Property(e => e.StatusBeforeReview)
            .HasColumnName("status_before_review");

        builder.Property(e => e.ContributionType)
            .HasColumnName("contribution_type")
            .IsRequired();

        builder.Property(e => e.UserNotes)
            .HasColumnName("user_notes")
            .HasMaxLength(2000);

        builder.Property(e => e.AdminFeedback)
            .HasColumnName("admin_feedback")
            .HasMaxLength(2000);

        builder.Property(e => e.ReviewingAdminId)
            .HasColumnName("reviewing_admin_id");

        builder.Property(e => e.ReviewStartedAt)
            .HasColumnName("review_started_at");

        builder.Property(e => e.ReviewLockExpiresAt)
            .HasColumnName("review_lock_expires_at");

        builder.Property(e => e.ResolvedAt)
            .HasColumnName("resolved_at");

        builder.Property(e => e.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(e => e.ModifiedAt)
            .HasColumnName("modified_at");

        builder.Property(e => e.CreatedBy)
            .HasColumnName("created_by");

        builder.Property(e => e.ModifiedBy)
            .HasColumnName("modified_by");

        // #3651 — concorrenza ottimistica via `xmin` (colonna di sistema PostgreSQL), al posto
        // della `bytea` che nessun trigger popolava più dopo #2305.
        builder.Property(e => e.Xmin)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();

        // Issue #3665: Added for Phase 4 - Proposal System
        builder.Property(e => e.SourcePrivateGameId)
            .HasColumnName("source_private_game_id");

        // Task 4: Game Cover-da-PDF - pending cover fields for CoverChange contributions
        builder.Property(e => e.PendingCoverR2Key)
            .HasColumnName("pending_cover_r2_key")
            .HasMaxLength(512);

        builder.Property(e => e.CoverPageIndex)
            .HasColumnName("cover_page_index");

        builder.Property(e => e.SourcePdfDocumentId)
            .HasColumnName("source_pdf_document_id");

        // Indexes
        builder.HasIndex(e => e.UserId)
            .HasDatabaseName("ix_share_requests_user_id");

        builder.HasIndex(e => e.SourceGameId)
            .HasDatabaseName("ix_share_requests_source_game_id");

        builder.HasIndex(e => e.Status)
            .HasDatabaseName("ix_share_requests_status");

        builder.HasIndex(e => e.ReviewingAdminId)
            .HasDatabaseName("ix_share_requests_reviewing_admin_id")
            .HasFilter("reviewing_admin_id IS NOT NULL");

        builder.HasIndex(e => new { e.UserId, e.SourceGameId, e.Status })
            .HasDatabaseName("ix_share_requests_user_source_status");

        builder.HasIndex(e => e.ReviewLockExpiresAt)
            .HasDatabaseName("ix_share_requests_review_lock_expires_at")
            .HasFilter("review_lock_expires_at IS NOT NULL");

        // Issue #3665: Index for SourcePrivateGameId
        builder.HasIndex(e => e.SourcePrivateGameId)
            .HasDatabaseName("ix_share_requests_source_private_game_id")
            .HasFilter("source_private_game_id IS NOT NULL");

        // #5079: at most one open (Pending, InReview, ChangesRequested) or approved proposal per private game. Two
        // concurrent proposals both passed the handler's check; an approved game is not proposed again. A rejected or
        // withdrawn proposal leaves the index, so the game can be proposed again after it.
        builder.HasIndex(e => e.SourcePrivateGameId, "ux_share_requests_one_proposal_per_private_game")
            .IsUnique()
            .HasFilter("contribution_type = 2 AND status IN (0, 1, 2, 3) AND source_private_game_id IS NOT NULL");

        // Relationships
        builder.HasOne(e => e.SourceGame)
            .WithMany()
            .HasForeignKey(e => e.SourceGameId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.TargetSharedGame)
            .WithMany()
            .HasForeignKey(e => e.TargetSharedGameId)
            .OnDelete(DeleteBehavior.SetNull);

        // Issue #3665: Relationship with PrivateGame for NewGameProposal contributions
        builder.HasOne(e => e.PrivateGame)
            .WithMany()
            .HasForeignKey(e => e.SourcePrivateGameId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(e => e.AttachedDocuments)
            .WithOne(d => d.ShareRequest)
            .HasForeignKey(d => d.ShareRequestId)
            .OnDelete(DeleteBehavior.Cascade);

        // #5515: SET NULL — la richiesta resta, senza chi l'ha toccata per ultimo.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.ModifiedBy)
            .OnDelete(DeleteBehavior.SetNull);

        // #5515: SET NULL — chi ha creato la richiesta, sempre uguale a user_id; la traccia resta, anonima.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.CreatedBy)
            .OnDelete(DeleteBehavior.SetNull);

        // #5515, gruppo E: SET NULL — l'admin che ha revisionato. Una richiesta già chiusa resta col revisore a NULL; una
        // ancora in revisione la cancellazione dell'account la rilascia prima (ReleaseDepartingReviewerReviewsCommand,
        // decisione D2). La chiave usa l'indice parziale ix_share_requests_reviewing_admin_id.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.ReviewingAdminId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
