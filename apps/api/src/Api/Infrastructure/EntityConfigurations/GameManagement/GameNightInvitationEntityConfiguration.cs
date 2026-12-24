using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations.GameManagement;

/// <summary>
/// EF Core configuration for <see cref="GameNightInvitationEntity"/>.
/// Issue #607 (Wave A.5a): GameNight token-based RSVP backend extension.
/// </summary>
/// <remarks>
/// <para>
/// Indexes:
/// <list type="bullet">
///   <item><c>IX_game_night_invitations_token</c> — UNIQUE on Token, supports the
///         primary public lookup path (<c>GET /api/v1/invites/{token}</c>).</item>
///   <item><c>IX_game_night_invitations_event_email_status</c> — composite on
///         (GameNightId, Email, Status), supports the duplicate-pending guard
///         in <c>CreateGameNightInvitationByEmailCommand</c>.</item>
///   <item><c>IX_game_night_invitations_event_status</c> — composite on
///         (GameNightId, Status), supports the AcceptedSoFar count.</item>
///   <item><c>IX_game_night_invitations_responded_by_user_id</c> — on RespondedByUserId, only where
///         there is one: #5447, the nights where an account sits as an email guest
///         (<c>PlayerFindability</c>, at every user search).</item>
/// </list>
/// </para>
/// <para>
/// FK: <c>GameNightId → game_night_events.id</c> with cascade delete, so
/// cancelling a parent event purges its invitations atomically.
/// </para>
/// </remarks>
internal class GameNightInvitationEntityConfiguration
    : IEntityTypeConfiguration<GameNightInvitationEntity>
{
    public void Configure(EntityTypeBuilder<GameNightInvitationEntity> builder)
    {
        builder.ToTable("game_night_invitations");
        builder.HasKey(i => i.Id);

        builder.Property(i => i.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(i => i.Token).HasColumnName("token").HasMaxLength(32).IsRequired();
        builder.Property(i => i.GameNightId).HasColumnName("game_night_id").IsRequired();
        builder.Property(i => i.Email).HasColumnName("email").HasMaxLength(320).IsRequired();
        builder.Property(i => i.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(i => i.ExpiresAt).HasColumnName("expires_at").IsRequired();
        builder.Property(i => i.RespondedAt).HasColumnName("responded_at");
        builder.Property(i => i.RespondedByUserId).HasColumnName("responded_by_user_id");
        builder.Property(i => i.RespondedByName)
            .HasColumnName("responded_by_name")
            .HasMaxLength(120);
        builder.Property(i => i.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(i => i.CreatedBy).HasColumnName("created_by");

        // #4744: optimistic concurrency via PostgreSQL's xmin system column (ADR-060). Server-owned and
        // collision-safe (xmin is the id of the transaction that last wrote the row); there is no column to create.
        builder.Property(i => i.Xmin)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();

        builder.HasIndex(i => i.Token)
            .HasDatabaseName("IX_game_night_invitations_token")
            .IsUnique();

        // #4846: the opt-out looks the invitation up by this key. Unique, and NULLs do not collide in Postgres, so a row
        // older than the column does not get in the way.
        builder.HasIndex(i => i.UnsubscribeKey)
            .HasDatabaseName("IX_game_night_invitations_unsubscribe_key")
            .IsUnique();

        builder.HasIndex(i => new { i.GameNightId, i.Email, i.Status })
            .HasDatabaseName("IX_game_night_invitations_event_email_status");

        builder.HasIndex(i => new { i.GameNightId, i.Status })
            .HasDatabaseName("IX_game_night_invitations_event_status");

        // #5447: the user search starts from the nights of the caller, and an email guest's nights are found by the
        // account that answered. Most invitations are never answered by an account: the index holds only those that are.
        builder.HasIndex(i => i.RespondedByUserId)
            .HasDatabaseName("IX_game_night_invitations_responded_by_user_id")
            .HasFilter("responded_by_user_id IS NOT NULL");

        builder.HasOne<GameNightEventEntity>()
            .WithMany()
            .HasForeignKey(i => i.GameNightId)
            .OnDelete(DeleteBehavior.Cascade);

        // #5515: SET NULL — l'organizzatore che ha invitato; l'invito resta alla serata.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.CreatedBy)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
