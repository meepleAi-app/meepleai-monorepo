using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserLibrary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations;

/// <summary>
/// EF Core configuration for GameSessionEntity.
/// Maps to "GameSessions" table with optimized indexes for queries.
/// </summary>
internal class GameSessionEntityConfiguration : IEntityTypeConfiguration<GameSessionEntity>
{
    public void Configure(EntityTypeBuilder<GameSessionEntity> builder)
    {
        builder.ToTable("GameSessions", t =>
        {
            // #5315: a catalog game or a private game, never both. "At most one" rather than "exactly one",
            // which the domain enforces on new sessions: PrivateGameId is ON DELETE SET NULL, and a private game
            // is also hard-deleted (PrivateGameRepository.DeleteAsync, the cascade from a deleted user). With
            // "exactly one" that SET NULL would violate the check and the delete of the game would fail.
            t.HasCheckConstraint(
                "CK_GameSessions_SingleGameSource",
                "\"GameId\" IS NULL OR \"PrivateGameId\" IS NULL");
        });

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).IsRequired();

        // Foreign key to Game. #5315: nullable, a session on a private game has PrivateGameId instead.
        builder.Property(e => e.GameId).IsRequired(false);
        builder.HasOne(e => e.Game)
            .WithMany()
            .HasForeignKey(e => e.GameId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Cascade);

        // Foreign key to PrivateGame (#5315): private-game sessions count in the quota and the history like
        // the others. SET NULL, like live_game_sessions.private_game_id: the history row outlives the game.
        builder.Property(e => e.PrivateGameId).IsRequired(false);
        builder.HasOne<PrivateGameEntity>()
            .WithMany()
            .HasForeignKey(e => e.PrivateGameId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        // Foreign key to User (creator) - Issue #3070: Session quota enforcement
        builder.Property(e => e.CreatedByUserId)
            .IsRequired(false); // Nullable for backwards compatibility
        builder.HasOne(e => e.CreatedByUser)
            .WithMany()
            .HasForeignKey(e => e.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // Session properties
        builder.Property(e => e.Status)
            .IsRequired()
            .HasMaxLength(32);

        builder.Property(e => e.StartedAt)
            .IsRequired();

        builder.Property(e => e.CompletedAt)
            .IsRequired(false);

        builder.Property(e => e.WinnerName)
            .HasMaxLength(256)
            .IsRequired(false);

        builder.Property(e => e.Notes)
            .HasMaxLength(2000)
            .IsRequired(false);

        // Players stored as JSON
        builder.Property(e => e.PlayersJson)
            .IsRequired()
            .HasDefaultValue("[]");

        // Indexes for performance
        // Index on GameId for querying sessions by game
        builder.HasIndex(e => e.GameId)
            .HasDatabaseName("IX_GameSessions_GameId");

        // #5315: sessions by private game. Partial: the column is null for every catalog session.
        builder.HasIndex(e => e.PrivateGameId)
            .HasDatabaseName("IX_GameSessions_PrivateGameId")
            .HasFilter("\"PrivateGameId\" IS NOT NULL");

        // Composite index on Status + StartedAt for filtering active/recent sessions
        builder.HasIndex(e => new { e.Status, e.StartedAt })
            .HasDatabaseName("IX_GameSessions_Status_StartedAt");

        // Index on StartedAt for chronological queries
        builder.HasIndex(e => e.StartedAt)
            .HasDatabaseName("IX_GameSessions_StartedAt");

        // Issue #3070: Index on CreatedByUserId + Status for quota queries
        builder.HasIndex(e => new { e.CreatedByUserId, e.Status })
            .HasDatabaseName("IX_GameSessions_CreatedByUserId_Status");
    }
}
