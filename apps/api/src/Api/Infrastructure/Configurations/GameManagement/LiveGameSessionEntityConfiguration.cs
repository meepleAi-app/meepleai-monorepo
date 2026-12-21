using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.UserLibrary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.Configurations.GameManagement;

/// <summary>
/// EF Core configuration for LiveGameSessionEntity.
/// Issue #4750: Table schema, indexes, and relationships for live game sessions.
/// </summary>
internal sealed class LiveGameSessionEntityConfiguration : IEntityTypeConfiguration<LiveGameSessionEntity>
{
    /// <summary>
    /// Name of the partial index on <c>tracking_session_id</c> (non-null only). #4780: unique, so a tracking
    /// Session has at most one live game. Single source of truth for the index declaration below and for the
    /// Postgres 23505 catch in <c>GoLiveSessionCommandHandler</c>, which maps a second live game to 409.
    /// </summary>
    public const string TrackingSessionIdIndexName = "ix_live_game_sessions_tracking_session_id";

    public void Configure(EntityTypeBuilder<LiveGameSessionEntity> builder)
    {
        builder.ToTable("live_game_sessions", t =>
        {
            // #5315: un gioco del catalogo o un gioco privato, non entrambi. «Al più uno» e non «esattamente
            // uno»: la partita a nome libero non ha nessuno dei due, e lo stesso la partita il cui gioco è stato
            // cancellato (ON DELETE SET NULL su entrambe le chiavi).
            t.HasCheckConstraint(
                "ck_live_game_sessions_single_game_source",
                "game_id IS NULL OR private_game_id IS NULL");
        });

        builder.HasKey(e => e.Id);

        // --- Scalar Properties ---

        builder.Property(e => e.Id)
            .HasColumnName("id");

        builder.Property(e => e.SessionCode)
            .HasColumnName("session_code")
            .HasMaxLength(6)
            .IsRequired();

        builder.Property(e => e.GameId)
            .HasColumnName("game_id");

        // #5315: il gioco privato della partita. Mai in game_id, che punta a shared_games.
        builder.Property(e => e.PrivateGameId)
            .HasColumnName("private_game_id");

        builder.Property(e => e.GameName)
            .HasColumnName("game_name")
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(e => e.ToolkitId)
            .HasColumnName("toolkit_id");

        // #5369: nullable — l'account di chi l'ha creata si può cancellare, e la partita resta ai giocatori.
        builder.Property(e => e.CreatedByUserId)
            .HasColumnName("created_by_user_id")
            .IsRequired(false);

        builder.Property(e => e.Visibility)
            .HasColumnName("visibility")
            .IsRequired();

        builder.Property(e => e.GroupId)
            .HasColumnName("group_id");

        builder.Property(e => e.Status)
            .HasColumnName("status")
            .IsRequired();

        builder.Property(e => e.CurrentTurnIndex)
            .HasColumnName("current_turn_index")
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(e => e.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(e => e.StartedAt)
            .HasColumnName("started_at");

        builder.Property(e => e.PausedAt)
            .HasColumnName("paused_at");

        builder.Property(e => e.CompletedAt)
            .HasColumnName("completed_at");

        builder.Property(e => e.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        builder.Property(e => e.LastSavedAt)
            .HasColumnName("last_saved_at");

        builder.Property(e => e.Notes)
            .HasColumnName("notes")
            .HasMaxLength(2000);

        builder.Property(e => e.CurrentPhaseIndex)
            .HasColumnName("current_phase_index")
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(e => e.TurnAdvancePolicy)
            .HasColumnName("turn_advance_policy")
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(e => e.LastSnapshotTimestamp)
            .HasColumnName("last_snapshot_timestamp");

        builder.Property(e => e.PhaseNamesJson)
            .HasColumnName("phase_names_json")
            .HasColumnType("jsonb");

        builder.Property(e => e.SnapshotTriggerConfigJson)
            .HasColumnName("snapshot_trigger_config_json")
            .HasColumnType("jsonb");

        builder.Property(e => e.AgentMode)
            .HasColumnName("agent_mode")
            .IsRequired()
            .HasDefaultValue(0);

        // chat_session_id column retained in DB (nullable, all rows null); domain property removed per ADR-083 SP0.
        // EF no longer maps it — column is unused but safe to leave for a future migration if needed.

        builder.Property(e => e.TrackingSessionId)
            .HasColumnName("tracking_session_id");

        // ADR-083 #2587 Slice 1: correlated GameManagement.GameSession (quota/lifecycle aggregate).
        builder.Property(e => e.CorrelatedGameSessionId)
            .HasColumnName("correlated_game_session_id");

        // --- JSON Columns ---

        builder.Property(e => e.ScoringConfigJson)
            .HasColumnName("scoring_config_json")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(e => e.GameStateJson)
            .HasColumnName("game_state_json")
            .HasColumnType("jsonb");

        builder.Property(e => e.TurnOrderJson)
            .HasColumnName("turn_order_json")
            .HasColumnType("jsonb");

        builder.Property(e => e.DisputesJson)
            .HasColumnName("disputes_json")
            .HasColumnType("jsonb");

        builder.Property(e => e.SetupChecklistJson)
            .HasColumnName("setup_checklist_json")
            .HasColumnType("jsonb");

        // --- Concurrency Token ---

        // Optimistic concurrency via PostgreSQL's xmin system column (Issue #2305).
        // Replaces the legacy bytea row_version + ef_update_row_version() trigger.
        // Server-owned, collision-safe (xmin = unique transaction id per row UPDATE).
        builder.Property(e => e.Xmin)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();

        // --- Indexes ---

        builder.HasIndex(e => e.SessionCode)
            .HasDatabaseName("ix_live_game_sessions_session_code")
            .IsUnique();

        builder.HasIndex(e => e.CreatedByUserId)
            .HasDatabaseName("ix_live_game_sessions_created_by_user_id");

        builder.HasIndex(e => new { e.CreatedByUserId, e.Status })
            .HasDatabaseName("ix_live_game_sessions_user_status");

        builder.HasIndex(e => new { e.GameId, e.Status })
            .HasDatabaseName("ix_live_game_sessions_game_status")
            .HasFilter("game_id IS NOT NULL");

        // #5315: lo stesso indice per i giochi privati (la partita in corso e l'ultima partita di un gioco).
        builder.HasIndex(e => new { e.PrivateGameId, e.Status })
            .HasDatabaseName("ix_live_game_sessions_private_game_status")
            .HasFilter("private_game_id IS NOT NULL");

        builder.HasIndex(e => e.Status)
            .HasDatabaseName("ix_live_game_sessions_status");

        builder.HasIndex(e => e.CreatedAt)
            .HasDatabaseName("ix_live_game_sessions_created_at")
            .IsDescending(true);

        // #2552: cross-BC lookups since SP2 filter on tracking_session_id (the companion id).
        // Partial index (non-null only) keeps it small — legacy pre-SP0 rows have null here.
        // #4780: unique — one live game per tracking Session. The go-live self-heal branch writes nothing
        // on the night, so only this index serializes two go-lives of a link InProgress with no live game.
        builder.HasIndex(e => e.TrackingSessionId)
            .IsUnique()
            .HasDatabaseName(TrackingSessionIdIndexName)
            .HasFilter("tracking_session_id IS NOT NULL");

        // --- Relationships ---

        builder.HasOne(e => e.Game)
            .WithMany()
            .HasForeignKey(e => e.GameId)
            .OnDelete(DeleteBehavior.SetNull);

        // #5315: SET NULL come game_id. Un gioco privato si cancella anche davvero (PrivateGameRepository.DeleteAsync,
        // la cascata dalla cancellazione dell'utente): la partita resta, senza gioco.
        builder.HasOne<PrivateGameEntity>()
            .WithMany()
            .HasForeignKey(e => e.PrivateGameId)
            .OnDelete(DeleteBehavior.SetNull);

        // #5369: SET NULL — la partita resta ai giocatori, senza chi l'ha creata.
        builder.HasOne(e => e.CreatedByUser)
            .WithMany()
            .HasForeignKey(e => e.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(e => e.Players)
            .WithOne(p => p.LiveGameSession)
            .HasForeignKey(p => p.LiveGameSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(e => e.Teams)
            .WithOne(t => t.LiveGameSession)
            .HasForeignKey(t => t.LiveGameSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(e => e.RoundScores)
            .WithOne(s => s.LiveGameSession)
            .HasForeignKey(s => s.LiveGameSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(e => e.TurnRecords)
            .WithOne(t => t.LiveGameSession)
            .HasForeignKey(t => t.LiveGameSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        // #2570 SP3 T2: diary entries — append-only, cascade on session delete
        builder.HasMany(e => e.DiaryEntries)
            .WithOne(d => d.LiveGameSession)
            .HasForeignKey(d => d.LiveGameSessionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
