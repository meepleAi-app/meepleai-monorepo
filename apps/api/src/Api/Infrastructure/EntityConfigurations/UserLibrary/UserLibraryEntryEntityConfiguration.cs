using Api.Infrastructure.Entities.UserLibrary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations.UserLibrary;

/// <summary>
/// EF Core configuration for UserLibraryEntryEntity.
/// Issue #3662: Updated to support both SharedGame and PrivateGame references.
/// </summary>
internal class UserLibraryEntryEntityConfiguration : IEntityTypeConfiguration<UserLibraryEntryEntity>
{
    public void Configure(EntityTypeBuilder<UserLibraryEntryEntity> builder)
    {
        builder.ToTable("user_library_entries");

        builder.HasKey(e => e.Id);

        // Ignore the obsolete GameId property - use SharedGameId instead
        builder.Ignore(e => e.GameId);

        // Issue #3662: Unique constraint for SharedGame entries
        // User can only have one entry per shared game
        builder.HasIndex(e => new { e.UserId, e.SharedGameId })
            .IsUnique()
            .HasDatabaseName("IX_UserLibraryEntries_UserId_SharedGameId")
            .HasFilter("shared_game_id IS NOT NULL");

        // Issue #3662: Unique constraint for PrivateGame entries
        // User can only have one entry per private game
        builder.HasIndex(e => new { e.UserId, e.PrivateGameId })
            .IsUnique()
            .HasDatabaseName("IX_UserLibraryEntries_UserId_PrivateGameId")
            .HasFilter("private_game_id IS NOT NULL");

        // Index for querying user's library
        builder.HasIndex(e => e.UserId)
            .HasDatabaseName("IX_UserLibraryEntries_UserId");

        // Index for querying by added date (for sorting)
        builder.HasIndex(e => e.AddedAt)
            .HasDatabaseName("IX_UserLibraryEntries_AddedAt");

        // Issue #4315: Composite index for activity timeline queries (UserId + AddedAt)
        builder.HasIndex(e => new { e.UserId, e.AddedAt })
            .HasDatabaseName("IX_UserLibraryEntries_UserId_AddedAt");

        // Index for private PDF association
        builder.HasIndex(e => e.PrivatePdfId)
            .HasDatabaseName("IX_UserLibraryEntries_PrivatePdfId");

        // Issue #3662: SharedGameId and PrivateGameId column properties
        builder.Property(e => e.SharedGameId)
            .HasColumnName("shared_game_id")
            .IsRequired(false);

        builder.Property(e => e.PrivateGameId)
            .HasColumnName("private_game_id")
            .IsRequired(false);

        // Properties
        builder.Property(e => e.AddedAt)
            .IsRequired();

        builder.Property(e => e.Notes)
            .HasMaxLength(500);

        builder.Property(e => e.IsFavorite)
            .HasDefaultValue(false);

        // Ownership declaration
        builder.Property(e => e.OwnershipDeclaredAt)
            .IsRequired(false);

        // Game state properties
        builder.Property(e => e.CurrentState)
            .IsRequired()
            .HasDefaultValue(0); // Nuovo = 0

        builder.Property(e => e.StateChangedAt)
            .IsRequired(false);

        builder.Property(e => e.StateNotes)
            .HasMaxLength(500)
            .IsRequired(false);

        // Game statistics properties
        builder.Property(e => e.TimesPlayed)
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(e => e.LastPlayed)
            .IsRequired(false);

        builder.Property(e => e.WinRate)
            .HasColumnType("decimal(5,2)")
            .IsRequired(false);

        builder.Property(e => e.AvgDuration)
            .IsRequired(false);

        builder.Property(e => e.CompetitiveSessions)
            .IsRequired()
            .HasDefaultValue(0);

        // Optimistic concurrency control — #3651 lotto 6, pattern xmin di ADR-060.
        // `IsRowVersion()` su un `byte[]` non produce il mapping alla colonna di sistema su
        // Npgsql: serve la configurazione esplicita.
        builder.Property(e => e.Xmin)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();

        // Issue #4138 (expand): retired per-game agent configuration. Shadow property so the
        // column keeps its mapping — nullable as before, no schema change — while no code reads
        // or writes it. A later delivery drops the column.
        builder.Property<string?>(UserLibraryEntryEntity.RetiredCustomAgentConfigJson)
            .HasColumnType("jsonb")
            .IsRequired(false);

        // Custom PDF metadata
        builder.Property(e => e.CustomPdfUrl)
            .HasMaxLength(2048)
            .IsRequired(false);

        builder.Property(e => e.CustomPdfUploadedAt)
            .IsRequired(false);

        builder.Property(e => e.CustomPdfFileSizeBytes)
            .IsRequired(false);

        builder.Property(e => e.CustomPdfOriginalFileName)
            .HasMaxLength(255)
            .IsRequired(false);

        // Issue #4138: the GIN index on CustomAgentConfigJson is dropped now. An index is not part
        // of any code contract, and nothing queries that column any more.

        // Relationships
        builder.HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Issue #3662: Relationship to SharedGameCatalog (now nullable)
        builder.HasOne(e => e.SharedGame)
            .WithMany()
            .HasForeignKey(e => e.SharedGameId)
            .OnDelete(DeleteBehavior.Cascade);

        // Issue #3662: Relationship to PrivateGame
        // #5515: CASCADE, non SET NULL. CK_UserLibraryEntry_GameSource vuole un gioco, condiviso o privato: una voce
        // il cui gioco privato se ne va non può restare senza, e SET NULL la faceva fallire con 23514. Il gioco privato
        // si cancella davvero solo con il suo proprietario (DeletePrivateGame è un soft delete), e la cancellazione
        // dell'account riusciva solo perché la cascata users → user_library_entries parte prima di quella verso
        // private_games: l'ordine dei due trigger, cioè di creazione delle due chiavi.
        builder.HasOne(e => e.PrivateGame)
            .WithMany(pg => pg.LibraryEntries)
            .HasForeignKey(e => e.PrivateGameId)
            .OnDelete(DeleteBehavior.Cascade);

        // Relationship to PdfDocument (private PDF association)
        builder.HasOne(e => e.PdfDocument)
            .WithMany()
            .HasForeignKey(e => e.PrivatePdfId)
            .OnDelete(DeleteBehavior.SetNull);

        // Child entity collections
        builder.HasMany(e => e.Sessions)
            .WithOne(s => s.UserLibraryEntry)
            .HasForeignKey(s => s.UserLibraryEntryId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(e => e.Checklist)
            .WithOne(c => c.UserLibraryEntry)
            .HasForeignKey(c => c.UserLibraryEntryId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(e => e.Labels)
            .WithOne(l => l.UserLibraryEntry)
            .HasForeignKey(l => l.UserLibraryEntryId)
            .OnDelete(DeleteBehavior.Cascade);

        // Indexes for new query scenarios
        builder.HasIndex(e => e.CurrentState)
            .HasDatabaseName("IX_UserLibraryEntries_CurrentState");

        builder.HasIndex(e => new { e.UserId, e.CurrentState })
            .HasDatabaseName("IX_UserLibraryEntries_UserId_CurrentState");

        builder.HasIndex(e => e.LastPlayed)
            .HasDatabaseName("IX_UserLibraryEntries_LastPlayed");

        // Issue #3662: XOR constraint - Either SharedGameId OR PrivateGameId must be set, but not both
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_UserLibraryEntry_GameSource",
                "(shared_game_id IS NOT NULL AND private_game_id IS NULL) OR " +
                "(shared_game_id IS NULL AND private_game_id IS NOT NULL)");
        });

        // Issue #1824 (umbrella #1821 L3) — user-uploaded custom cover.
        builder.Property(e => e.CustomCoverR2Key)
            .HasMaxLength(512)
            .HasColumnName("custom_cover_r2_key")
            .IsRequired(false);
    }
}
