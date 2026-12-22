using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.Configurations.GameManagement;

/// <summary>
/// EF Core configuration for SessionPlayerEntity.
/// Issue #4750: Table schema, indexes, and relationships for session players.
/// </summary>
internal sealed class SessionPlayerEntityConfiguration : IEntityTypeConfiguration<SessionPlayerEntity>
{
    public void Configure(EntityTypeBuilder<SessionPlayerEntity> builder)
    {
        builder.ToTable("session_players");

        builder.HasKey(e => e.Id);

        // --- Scalar Properties ---

        builder.Property(e => e.Id)
            .HasColumnName("id");

        builder.Property(e => e.LiveGameSessionId)
            .HasColumnName("live_game_session_id")
            .IsRequired();

        builder.Property(e => e.UserId)
            .HasColumnName("user_id");

        // #5368: the account a seat is proposed to, until it answers.
        builder.Property(e => e.ProposedUserId)
            .HasColumnName("proposed_user_id");

        builder.Property(e => e.ProposedAt)
            .HasColumnName("proposed_at");

        // #5368: the account that declined the seat; a new proposal to it in the same game is a 409.
        builder.Property(e => e.DeclinedByUserId)
            .HasColumnName("declined_by_user_id");

        // #5447: the account's consent to the seat; the user search counts only a seat with it as «played together».
        builder.Property(e => e.ConsentedAt)
            .HasColumnName("consented_at");

        builder.Property(e => e.DisplayName)
            .HasColumnName("display_name")
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(e => e.AvatarUrl)
            .HasColumnName("avatar_url")
            .HasMaxLength(500);

        builder.Property(e => e.Color)
            .HasColumnName("color")
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(e => e.Role)
            .HasColumnName("role")
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(e => e.TeamId)
            .HasColumnName("team_id");

        builder.Property(e => e.TotalScore)
            .HasColumnName("total_score")
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(e => e.CurrentRank)
            .HasColumnName("current_rank")
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(e => e.JoinedAt)
            .HasColumnName("joined_at")
            .IsRequired();

        builder.Property(e => e.IsActive)
            .HasColumnName("is_active")
            .IsRequired()
            .HasDefaultValue(true);

        // --- Indexes ---

        builder.HasIndex(e => new { e.LiveGameSessionId, e.UserId })
            .HasDatabaseName("ix_session_players_session_user")
            .HasFilter("user_id IS NOT NULL")
            .IsUnique();

        builder.HasIndex(e => e.LiveGameSessionId)
            .HasDatabaseName("ix_session_players_session_id");

        builder.HasIndex(e => e.UserId)
            .HasDatabaseName("ix_session_players_user_id")
            .HasFilter("user_id IS NOT NULL");

        // #5368: the accept and decline routes find the seat proposed to the caller.
        builder.HasIndex(e => e.ProposedUserId)
            .HasDatabaseName("ix_session_players_proposed_user_id")
            .HasFilter("proposed_user_id IS NOT NULL");

        // #5368: for the SET NULL of an account deletion, which would otherwise scan the table.
        builder.HasIndex(e => e.DeclinedByUserId)
            .HasDatabaseName("ix_session_players_declined_by_user_id")
            .HasFilter("declined_by_user_id IS NOT NULL");

        // --- Relationships ---

        // LiveGameSession → cascade (session deletion removes all players)
        // Configured in LiveGameSessionEntityConfiguration

        builder.HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        // #5368: an account deleted while a seat waits for its answer takes the proposal with it; the seat stays a guest.
        // No navigation on purpose: a proposal grants nothing, so no read should join through it.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.ProposedUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // #5368: a deleted account takes its decline with it; nobody is left to propose to.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.DeclinedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(e => e.Team)
            .WithMany(t => t.Players)
            .HasForeignKey(e => e.TeamId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
