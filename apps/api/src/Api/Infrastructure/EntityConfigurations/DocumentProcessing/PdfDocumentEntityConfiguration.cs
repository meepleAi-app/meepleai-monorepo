using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations;

internal class PdfDocumentEntityConfiguration : IEntityTypeConfiguration<PdfDocumentEntity>
{
    public void Configure(EntityTypeBuilder<PdfDocumentEntity> builder)
    {
        builder.ToTable("pdf_documents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasMaxLength(64);
        builder.Property(e => e.FileName).IsRequired().HasMaxLength(256);
        builder.Property(e => e.FilePath).IsRequired().HasMaxLength(1024);
        builder.Property(e => e.FileSizeBytes).IsRequired();
        builder.Property(e => e.ContentType).IsRequired().HasMaxLength(128);
        builder.Property(e => e.UploadedByUserId).IsRequired(false).HasMaxLength(64); // #5369: l'account di chi l'ha caricato si può cancellare
        builder.Property(e => e.UploadedAt).IsRequired();
        builder.Property(e => e.Metadata).HasMaxLength(2048);
        // Issue #4215: New granular state tracking (enum stored as string)
        builder.Property(e => e.ProcessingState)
            .IsRequired()
            .HasMaxLength(32)
            .HasColumnName("processing_state")
            .HasDefaultValue("Pending")
            .HasConversion<string>(); // EF Core converts enum to string automatically

        builder.Property(e => e.ProcessingError).HasMaxLength(1024);

        // Slice D: heading-aware re-index — persisted structured elements (jsonb).
        builder.Property(e => e.StructuredElementsJson)
            .HasColumnName("structured_elements_json")
            .HasColumnType("jsonb")
            .IsRequired(false);

        // #4782: page map of ExtractedText (jsonb), kept next to the text so a re-index can still tell the pages apart.
        builder.Property(e => e.PageSpansJson)
            .HasColumnName("page_spans_json")
            .HasColumnType("jsonb")
            .IsRequired(false);

        // Issue #4216: Retry tracking configuration
        builder.Property(e => e.RetryCount)
            .IsRequired()
            .HasColumnName("retry_count")
            .HasDefaultValue(0);

        builder.Property(e => e.ErrorCategory)
            .HasMaxLength(32)
            .HasColumnName("error_category")
            .IsRequired(false);

        builder.Property(e => e.FailedAtState)
            .HasMaxLength(32)
            .HasColumnName("failed_at_state")
            .IsRequired(false);
        // Issue #1885: align with BC SharedGameCatalog convention (all other entities use
        // snake_case column names explicitly via HasColumnName). Without this mapping, EF
        // generated the column as PascalCase "SharedGameId", breaking the snake_case SQL
        // identifiers in migration 20260603120937. The companion migration
        // RenamePdfDocumentsSharedGameIdToSnakeCase performs the physical rename for
        // existing databases.
        builder.Property(e => e.SharedGameId)
            .HasColumnName("shared_game_id")
            .IsRequired(false);

        builder.HasOne<SharedGameEntity>()
            .WithMany()
            .HasForeignKey(e => e.SharedGameId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => new { e.SharedGameId, e.UploadedAt })
            .HasDatabaseName("ix_pdf_documents_shared_game_id_uploaded_at");

        // #5369: SET NULL. Prima di cancellare un account, la cancellazione toglie i PDF dell'utente che nessun altro
        // usa (DeleteDepartingUserPdfsCommand); i PDF del catalogo che un altro utente usa restano, senza uploader.
        builder.HasOne(e => e.UploadedBy)
            .WithMany()
            .HasForeignKey(e => e.UploadedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // AI-14: Hybrid search - PostgreSQL GENERATED stored tsvector column
        // Computed from "ExtractedText" + "FileName" via migration AddSearchVectorColumns. Ignored by EF Core since it's DB-managed.
        builder.Ignore(e => e.SearchVector);

        // Issue #2051: Multi-document collection support
        builder.Property(e => e.CollectionId).HasMaxLength(64);
        builder.Property(e => e.DocumentType).IsRequired().HasMaxLength(50).HasDefaultValue("base");
        builder.Property(e => e.SortOrder).IsRequired().HasDefaultValue(0);

        builder.HasOne(e => e.Collection)
            .WithMany(c => c.PdfDocuments)
            .HasForeignKey(e => e.CollectionId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(e => e.CollectionId);
        builder.HasIndex(e => new { e.CollectionId, e.SortOrder });

        // Issue #3664: Private game PDF support
        builder.Property(e => e.PrivateGameId).HasMaxLength(64).IsRequired(false);
        builder.HasIndex(e => e.PrivateGameId);

        // Admin Wizard: Processing priority for admin queue
        builder.Property(e => e.ProcessingPriority)
            .IsRequired()
            .HasMaxLength(16)
            .HasColumnName("processing_priority")
            .HasDefaultValue("Normal");

        // Issue #4219: Per-state timing fields for metrics and ETA
        builder.Property(e => e.UploadingStartedAt)
            .HasColumnName("uploading_started_at")
            .IsRequired(false);

        builder.Property(e => e.ExtractingStartedAt)
            .HasColumnName("extracting_started_at")
            .IsRequired(false);

        builder.Property(e => e.ChunkingStartedAt)
            .HasColumnName("chunking_started_at")
            .IsRequired(false);

        builder.Property(e => e.EmbeddingStartedAt)
            .HasColumnName("embedding_started_at")
            .IsRequired(false);

        builder.Property(e => e.IndexingStartedAt)
            .HasColumnName("indexing_started_at")
            .IsRequired(false);

        // Issue #5443: Document classification for pipeline routing
        builder.Property(e => e.DocumentCategory)
            .IsRequired()
            .HasMaxLength(32)
            .HasColumnName("document_category")
            .HasDefaultValue("Rulebook");

        builder.HasIndex(e => e.DocumentCategory)
            .HasDatabaseName("ix_pdf_documents_document_category");

        // Issue #5444: Self-referential FK for expansion/errata linkage
        builder.Property(e => e.BaseDocumentId)
            .HasColumnName("base_document_id")
            .IsRequired(false);

        builder.HasOne(e => e.BaseDocument)
            .WithMany()
            .HasForeignKey(e => e.BaseDocumentId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(e => e.BaseDocumentId)
            .HasDatabaseName("ix_pdf_documents_base_document_id");

        // Issue #5446: Copyright disclaimer and RAG active toggle
        builder.Property(e => e.CopyrightDisclaimerAcceptedAt)
            .HasColumnName("copyright_disclaimer_accepted_at")
            .IsRequired(false);

        builder.Property(e => e.CopyrightDisclaimerAcceptedBy)
            .HasColumnName("copyright_disclaimer_accepted_by")
            .IsRequired(false);

        builder.Property(e => e.IsActiveForRag)
            .IsRequired()
            .HasColumnName("is_active_for_rag")
            .HasDefaultValue(true);

        builder.HasIndex(e => e.IsActiveForRag)
            .HasDatabaseName("ix_pdf_documents_is_active_for_rag");

        // RAG Copyright KB Cards: license tier for citation rendering
        builder.Property(e => e.LicenseType)
            .IsRequired()
            .HasColumnName("license_type")
            .HasDefaultValue(0);

        // Issue #5447: User-editable version label
        builder.Property(e => e.VersionLabel)
            .HasMaxLength(100)
            .HasColumnName("version_label")
            .IsRequired(false);

        // Issue #1673: Pipeline indexer version (nullable; backfilled to 'v0').
        builder.Property(e => e.IndexerVersion)
            .HasMaxLength(32)
            .HasColumnName("indexer_version")
            .IsRequired(false);

        builder.HasIndex(e => e.IndexerVersion)
            .HasDatabaseName("ix_pdf_documents_indexer_version");

        // Issue #1802: concorrenza ottimistica via xmin. #3651: ora lo è davvero.
        //
        // Qui c'era `builder.Property(e => e.RowVersion).IsRowVersion()` su una `byte[]`, con un
        // commento che dichiarava «Npgsql auto-maps to xmin». Non è così: Npgsql mappa a xmin solo
        // una proprietà `uint`, e lo snapshot del modello registrava infatti
        // `HasColumnType("bytea")` senza `HasColumnName("xmin")`. La colonna `bytea` veniva
        // popolata dal trigger `ef_update_row_version()`, che #2305 ha rimosso migrando le altre
        // entità a xmin — questa è rimasta indietro. Senza trigger il token restava NULL, non
        // cambiava mai fra un update e l'altro, e nessun conflitto era rilevabile in alcun
        // interleaving: misurato con due successi in `Reindex_RacesWithDelete`.
        //
        // #3633: il token NON rende deterministico l'esito di quella gara — due successi restano
        // legittimi quando il delete legge dopo il commit del reindex. Garantisce che un conflitto,
        // quando c'è, venga rilevato. Il test asserisce ora l'invariante, non il conteggio.
        //
        // Stesso pattern di LiveGameSessionEntityConfiguration:148-152 e GameNightPlaylist.
        builder.Property(e => e.Xmin)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();

        // E5-1: Language confidence and override
        builder.Property(e => e.LanguageConfidence)
            .HasColumnName("language_confidence")
            .IsRequired(false);

        builder.Property(e => e.LanguageOverride)
            .HasMaxLength(10)
            .HasColumnName("language_override")
            .IsRequired(false);

        // PDF deduplication: SHA-256 content hash
        builder.Property(e => e.ContentHash)
            .HasMaxLength(64)
            .HasColumnName("content_hash")
            .IsRequired(false);

        builder.HasIndex(e => new { e.ContentHash, e.SharedGameId })
            .HasDatabaseName("ix_pdf_documents_content_hash_shared_game_id");

        builder.HasIndex(e => new { e.ContentHash, e.PrivateGameId })
            .HasDatabaseName("ix_pdf_documents_content_hash_private_game_id");

        // BE-1 #1588: composite index for cross-game per-user paginated listing
        // (GET /api/v1/kb-docs). Without this, the user-scoped query degrades to
        // a sequential scan on a multi-million-row table. The DESCENDING order on
        // ProcessedAt matches the sortBy=recent default (coalesced with UploadedAt
        // at query time; the index covers ProcessedAt only and Postgres handles
        // the COALESCE in the filter step).
        builder.HasIndex(e => new { e.UploadedByUserId, e.ProcessedAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_pdf_documents_uploaded_by_user_id_processed_at_desc");

        // Issue #1687: User-editable display title (varchar(200) NULL).
        builder.Property(e => e.Title)
            .HasMaxLength(200)
            .HasColumnName("title")
            .IsRequired(false);

        // Issue #1687: Tags stored as PG text[] for native array operators
        // (@>, &&, ANY). Forward-compat with #1686 server-side facets.
        builder.Property(e => e.Tags)
            .HasColumnName("tags")
            .HasColumnType("text[]")
            .IsRequired()
            .HasDefaultValueSql("'{}'::text[]");

        // Issue #1687: Audit columns (last-write-wins per D-3, no RowVersion in v1).
        builder.Property(e => e.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired(false);

        builder.Property(e => e.UpdatedBy)
            .HasColumnName("updated_by")
            .IsRequired(false);

        // Issue #1687: GIN index on tags array for fast containment queries.
        // Forward-compat with #1686 facets (?tags=strategy filter) — cheap to add now.
        builder.HasIndex(e => e.Tags)
            .HasDatabaseName("IX_pdf_documents_tags_gin")
            .HasMethod("gin");

        // Issue #1831 — L4 PDF first-page cover extraction (umbrella #1821).
        builder.Property(e => e.CoverR2Key)
            .HasMaxLength(512)
            .HasColumnName("cover_r2_key")
            .IsRequired(false);

        builder.Property(e => e.CoverGenerationStatus)
            .IsRequired()
            .HasMaxLength(32)
            .HasColumnName("cover_generation_status")
            .HasDefaultValue("Pending");

        builder.Property(e => e.CoverPageIndex)
            .HasColumnName("cover_page_index")
            .IsRequired(false);

        builder.Property(e => e.CoverGenerationError)
            .HasMaxLength(512)
            .HasColumnName("cover_generation_error")
            .IsRequired(false);

        // #3373 D1: bounded-retry counter for transient cover-generation failures.
        builder.Property(e => e.CoverGenerationAttempts)
            .IsRequired()
            .HasColumnName("cover_generation_attempts")
            .HasDefaultValue(0);

        // Issue #3435 (SP1): marker for the automatic image-region hi_res seed pass (NULL = never seeded).
        builder.Property(e => e.ImageRegionsSeededAt)
            .HasColumnName("image_regions_seeded_at")
            .IsRequired(false);

        // Issue #3435 (SP1 slice 2): failed hi_res-seed attempt counter (dead-letter cap).
        builder.Property(e => e.ImageRegionSeedAttempts)
            .IsRequired()
            .HasColumnName("image_region_seed_attempts")
            .HasDefaultValue(0);

        builder.HasIndex(e => e.CoverGenerationStatus)
            .HasDatabaseName("ix_pdf_documents_cover_generation_status");

        // #5515: SET NULL — l'accettazione resta, letta da copyright_disclaimer_accepted_at; si perde solo chi l'ha accettata.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.CopyrightDisclaimerAcceptedBy)
            .OnDelete(DeleteBehavior.SetNull);

        // #5515: SET NULL — il documento resta, senza chi ne ha modificato i metadati.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.UpdatedBy)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
