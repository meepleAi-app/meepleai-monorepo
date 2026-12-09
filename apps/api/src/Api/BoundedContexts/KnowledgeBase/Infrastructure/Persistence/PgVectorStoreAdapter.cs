using System.Data;
using System.Data.Common;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using DomainVector = Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects.Vector;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;

/// <summary>
/// pgvector-backed implementation of IVectorStoreAdapter.
/// Uses a dedicated pgvector_embeddings table with HNSW indexing for similarity search.
/// </summary>
internal sealed class PgVectorStoreAdapter : IVectorStoreAdapter
{
    private readonly MeepleAiDbContext _context;
    private readonly ILogger<PgVectorStoreAdapter> _logger;

    private const string TableName = "pgvector_embeddings";

    /// <summary>
    /// The vector documents of the PDFs named by the document filter.
    /// </summary>
    /// <remarks>
    /// Issue #4243. The filter is a list of <c>pdf_documents.Id</c>: it is what <c>text_chunks</c>
    /// carries, so it is what the keyword arm compares, and it is what KbQuality and the global
    /// search facets pass. This table knows a chunk only by its vector document, whose id is a
    /// different Guid: comparing the list with <c>vector_document_id</c> matched nothing, and the
    /// vector arm came back empty whenever a caller filtered by document.
    /// </remarks>
    private const string VectorDocumentsOfPdfs =
        "SELECT \"Id\" FROM vector_documents WHERE \"PdfDocumentId\" = ANY(@pdfDocumentIds)";

    /// <summary>
    /// #5281: the vector documents of the PDFs the viewer may read — the public ones and theirs. In the WHERE, before
    /// the LIMIT: the game filter alone let a user's private upload answer everyone.
    /// </summary>
    private static readonly string VectorDocumentsVisible =
        "SELECT vdv.\"Id\" FROM vector_documents vdv JOIN pdf_documents pdv ON pdv.\"Id\" = vdv.\"PdfDocumentId\" WHERE "
        + PdfVisibility.SqlPredicate("pdv");

    /// <summary>
    /// Il vettore di un chunk che ha figli non è un candidato.
    /// </summary>
    /// <remarks>
    /// #4955. È il genitore di <c>AdvancedChunkingService</c>: con un'estrazione senza titoli è il
    /// documento intero, fino a 270.000 caratteri di <c>text_content</c>, e il suo vettore è quello
    /// dell'inizio del testo, troncato per l'embedding. Sul gate arrivava fino al quinto posto della
    /// fusione fra giochi: una ricerca che prende cinque passaggi passava il manuale intero di un
    /// altro gioco. Il suo testo è tutto nei figli. Una riga senza <c>source_chunk_id</c> (foto,
    /// embedding scritto senza il suo chunk) non ha figli e resta. Lo stesso filtro sta nei due
    /// percorsi full-text (<c>KeywordSearchService</c>, <c>TextChunkSearchService</c>).
    /// </remarks>
    private static string NotAParent(string sourceChunkColumn) =>
        $"""NOT EXISTS (SELECT 1 FROM text_chunks AS child WHERE child."ParentChunkId" = {sourceChunkColumn})""";

    public PgVectorStoreAdapter(
        MeepleAiDbContext context,
        ILogger<PgVectorStoreAdapter> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<List<Embedding>> SearchAsync(
        Guid gameId,
        DomainVector queryVector,
        int topK,
        double minScore,
        PdfViewer viewer,
        IReadOnlyList<Guid>? pdfDocumentIds = null,
        CancellationToken cancellationToken = default)
    {
        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        // Build SQL with cosine distance operator.
        // pgvector <=> returns cosine distance (0 = identical, 2 = opposite).
        // Similarity = 1 - distance.
        // #3740: `lang` (column 8) is SELECTed and carried onto Embedding.Language. Omitting it does
        // not surface as a null — Embedding.Language has the initializer "en", so every candidate
        // reached callers marked English whatever the chunk's real language was.
        var sql = $"""
            SELECT id, vector_document_id, text_content, model, chunk_index, page_number, role_tags,
                   1 - (vector <=> @queryVector) AS similarity,
                   lang,
                   is_translation
            FROM {TableName}
            WHERE game_id = @gameId
              AND 1 - (vector <=> @queryVector) >= @minScore
              AND {NotAParent($"{TableName}.source_chunk_id")}
              AND vector_document_id IN ({VectorDocumentsVisible})
            """;

        if (pdfDocumentIds is { Count: > 0 })
        {
            sql += "\n  AND vector_document_id IN (" + VectorDocumentsOfPdfs + ")";
        }

        sql += $"""

            ORDER BY vector <=> @queryVector
            LIMIT @topK
            """;

        var command = (NpgsqlCommand)connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = sql;

            var pgVector = new Pgvector.Vector(queryVector.Values);
            command.Parameters.AddWithValue("@queryVector", pgVector);
            command.Parameters.AddWithValue("@gameId", gameId);
            command.Parameters.AddWithValue("@minScore", minScore);
            command.Parameters.AddWithValue("@topK", topK);
            command.Parameters.Add(PdfVisibility.SqlParameter(viewer));

            if (pdfDocumentIds is { Count: > 0 })
            {
                command.Parameters.AddWithValue("@pdfDocumentIds", pdfDocumentIds.ToArray());
            }

            var results = new List<Embedding>();

            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = reader.GetGuid(0);
                    var vectorDocumentId = reader.GetGuid(1);
                    var textContent = reader.GetString(2);
                    var model = reader.GetString(3);
                    var chunkIndex = reader.GetInt32(4);
                    var pageNumber = reader.GetInt32(5);
                    // Issue #1391: denormalized role_tags (mirrors text_chunks.role_tags).
                    var roleTags = reader.GetInt32(6);
                    // #3740 column 8: chunk language. Nullable for pre-AI-09 rows → fall back to "en",
                    // which is what those rows resolved to before this column was projected.
                    var lang = await ReadLanguageAsync(reader, 8, cancellationToken).ConfigureAwait(false);

                    // Use placeholder vector for search results (actual vector not needed by callers)
                    var placeholderVector = DomainVector.CreatePlaceholder(queryVector.Dimensions);
                    var embedding = new Embedding(
                        id: id,
                        vectorDocumentId: vectorDocumentId,
                        textContent: textContent,
                        vector: placeholderVector,
                        model: model,
                        chunkIndex: chunkIndex,
                        pageNumber: Math.Max(1, pageNumber),
                        language: lang,
                        // #4482 column 9: the English translation of a chunk of a non-English PDF.
                        isTranslation: reader.GetBoolean(9),
                        roleTags: roleTags);

                    results.Add(embedding);
                }
            }

            _logger.LogInformation(
                "pgvector search returned {ResultCount} results for gameId={GameId} (minScore={MinScore}, topK={TopK})",
                results.Count, gameId, minScore, topK);

            return results;
        }
    }

    /// <summary>
    /// Score-returning variant of <see cref="SearchAsync"/>.
    /// Copies the same SQL and reader loop but ALSO reads the <c>similarity</c> column (index 7)
    /// and returns <see cref="ScoredEmbedding"/> pairs.
    /// The existing <see cref="SearchAsync"/> is NOT modified (other RAG callers depend on it).
    /// Issue #1653: F3-FU-4 — per-document scored similarity-search.
    /// </summary>
    public async Task<List<ScoredEmbedding>> SearchWithScoresAsync(
        Guid gameId,
        DomainVector queryVector,
        int topK,
        double minScore,
        PdfViewer viewer,
        IReadOnlyList<Guid>? pdfDocumentIds = null,
        CancellationToken cancellationToken = default)
    {
        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        // RRF fusion-key fix: JOIN vector_documents to resolve the owning PdfDocumentId so hybrid
        // fusion can key vector results on {PdfDocumentId}_{ChunkIndex} (matching the keyword arm).
        // PdfDocumentId is column 7, similarity column 8, heading column 9.
        // #3270: LEFT JOIN text_chunks on source_chunk_id to carry the chunk heading for the
        // heading-match boost — LEFT (not INNER) so a pre-SP2 embedding with a null source_chunk_id
        // still returns its row with heading=null instead of being dropped. text_chunks."Id" is the
        // PK, so the join is 1:0-or-1 (no row fan-out).
        // SP-C (#3407): reuse the SAME LEFT JOIN to carry the chunk's char offsets and normalized
        // bounding boxes (columns 10/11/12) for citation region grounding. NOTE these are snake_case
        // columns (HasColumnName) → UNQUOTED, unlike the default-PascalCase tc."Heading".
        var sql = $"""
            SELECT e.id, e.vector_document_id, e.text_content, e.model, e.chunk_index, e.page_number, e.role_tags,
                   vd."PdfDocumentId",
                   1 - (e.vector <=> @queryVector) AS similarity,
                   tc."Heading",
                   tc.char_start, tc.char_end, tc.bounding_boxes_json,
                   e.lang,
                   e.source_chunk_id,
                   e.is_translation
            FROM {TableName} e
            JOIN vector_documents vd ON vd."Id" = e.vector_document_id
            JOIN pdf_documents pd ON pd."Id" = vd."PdfDocumentId"
            LEFT JOIN text_chunks tc ON tc."Id" = e.source_chunk_id
            WHERE e.game_id = @gameId
              AND 1 - (e.vector <=> @queryVector) >= @minScore
              AND {NotAParent("e.source_chunk_id")}
              AND {PdfVisibility.SqlPredicate("pd")}
            """;

        if (pdfDocumentIds is { Count: > 0 })
        {
            sql += "\n  AND vd.\"PdfDocumentId\" = ANY(@pdfDocumentIds)";
        }

        sql += $"""

            ORDER BY e.vector <=> @queryVector
            LIMIT @topK
            """;

        var command = (NpgsqlCommand)connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = sql;

            var pgVector = new Pgvector.Vector(queryVector.Values);
            command.Parameters.AddWithValue("@queryVector", pgVector);
            command.Parameters.AddWithValue("@gameId", gameId);
            command.Parameters.AddWithValue("@minScore", minScore);
            command.Parameters.AddWithValue("@topK", topK);
            command.Parameters.Add(PdfVisibility.SqlParameter(viewer));

            if (pdfDocumentIds is { Count: > 0 })
            {
                command.Parameters.AddWithValue("@pdfDocumentIds", pdfDocumentIds.ToArray());
            }

            var results = new List<ScoredEmbedding>();

            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = reader.GetGuid(0);
                    var vectorDocumentId = reader.GetGuid(1);
                    var textContent = reader.GetString(2);
                    var model = reader.GetString(3);
                    var chunkIndex = reader.GetInt32(4);
                    var pageNumber = reader.GetInt32(5);
                    var roleTags = reader.GetInt32(6);
                    var pdfDocumentId = reader.GetGuid(7);
                    // Column 8: similarity = 1 - (vector <=> @queryVector)
                    var score = reader.GetDouble(8);
                    // #3270 Column 9: chunk heading via LEFT JOIN text_chunks on source_chunk_id (nullable).
                    var heading = await reader.IsDBNullAsync(9, cancellationToken).ConfigureAwait(false)
                        ? null
                        : reader.GetString(9);
                    // SP-C (#3407) Columns 10/11/12: chunk char offsets + normalized bounding boxes
                    // via the same LEFT JOIN (all nullable — null for the pre-coordinate corpus or a
                    // null source_chunk_id). bounding_boxes_json is jsonb → read as string.
                    var charStart = await reader.IsDBNullAsync(10, cancellationToken).ConfigureAwait(false)
                        ? (int?)null
                        : reader.GetInt32(10);
                    var charEnd = await reader.IsDBNullAsync(11, cancellationToken).ConfigureAwait(false)
                        ? (int?)null
                        : reader.GetInt32(11);
                    var boundingBoxesJson = await reader.IsDBNullAsync(12, cancellationToken).ConfigureAwait(false)
                        ? null
                        : reader.GetString(12);
                    // #3740 Column 13: chunk language. This is the arm the RAG gate measures, so an
                    // "en"-for-everything projection made any per-language reasoning unfalsifiable.
                    var lang = await ReadLanguageAsync(reader, 13, cancellationToken).ConfigureAwait(false);
                    // #4288 Column 14: the text_chunks row the embedding came from. KbQuality scores a
                    // hit by this id. Null when the embedding was written without it: a photo batch
                    // (no row to point to), a pre-SP2 embedding, or a row whose text chunk was not saved.
                    // #4384 linked the writers that left it null and backfilled the old rows.
                    var sourceChunkId = await reader.IsDBNullAsync(14, cancellationToken).ConfigureAwait(false)
                        ? (Guid?)null
                        : reader.GetGuid(14);

                    var placeholderVector = DomainVector.CreatePlaceholder(queryVector.Dimensions);
                    var embedding = new Embedding(
                        id: id,
                        vectorDocumentId: vectorDocumentId,
                        textContent: textContent,
                        vector: placeholderVector,
                        model: model,
                        chunkIndex: chunkIndex,
                        pageNumber: Math.Max(1, pageNumber),
                        language: lang,
                        sourceChunkId: sourceChunkId,
                        // #4482 Column 15: the English translation of a chunk of a non-English PDF. Like
                        // lang (#3740), an unprojected column would read as the default (false) for all.
                        isTranslation: reader.GetBoolean(15),
                        roleTags: roleTags,
                        pdfDocumentId: pdfDocumentId,
                        heading: heading,
                        boundingBoxesJson: boundingBoxesJson,
                        charStart: charStart,
                        charEnd: charEnd);

                    results.Add(new ScoredEmbedding(embedding, score));
                }
            }

            _logger.LogInformation(
                "pgvector scored search returned {ResultCount} results for gameId={GameId} (minScore={MinScore}, topK={TopK})",
                results.Count, gameId, minScore, topK);

            return results;
        }
    }

    /// <inheritdoc/>
    public async Task<List<Embedding>> SearchByMultipleGameIdsAsync(
        IReadOnlyList<Guid> gameIds,
        DomainVector queryVector,
        int topK,
        double minScore,
        PdfViewer viewer,
        IReadOnlyList<Guid>? pdfDocumentIds = null,
        CancellationToken cancellationToken = default)
    {
        if (gameIds is not { Count: > 0 })
            return new List<Embedding>();

        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        // Build SQL with IN clause for multiple game_ids
        // #3740: same `lang` projection as SearchAsync (column 8) — session-aware RAG spans a primary
        // game plus its expansions, so a mixed-language candidate set is the normal case here.
        var sql = $"""
            SELECT id, vector_document_id, text_content, model, chunk_index, page_number, role_tags,
                   1 - (vector <=> @queryVector) AS similarity,
                   lang,
                   is_translation
            FROM {TableName}
            WHERE game_id = ANY(@gameIds)
              AND 1 - (vector <=> @queryVector) >= @minScore
              AND {NotAParent($"{TableName}.source_chunk_id")}
              AND vector_document_id IN ({VectorDocumentsVisible})
            """;

        if (pdfDocumentIds is { Count: > 0 })
        {
            sql += "\n  AND vector_document_id IN (" + VectorDocumentsOfPdfs + ")";
        }

        sql += $"""

            ORDER BY vector <=> @queryVector
            LIMIT @topK
            """;

        var command = (NpgsqlCommand)connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = sql;

            var pgVector = new Pgvector.Vector(queryVector.Values);
            command.Parameters.AddWithValue("@queryVector", pgVector);
            command.Parameters.AddWithValue("@gameIds", gameIds.ToArray());
            command.Parameters.AddWithValue("@minScore", minScore);
            command.Parameters.AddWithValue("@topK", topK);
            command.Parameters.Add(PdfVisibility.SqlParameter(viewer));

            if (pdfDocumentIds is { Count: > 0 })
            {
                command.Parameters.AddWithValue("@pdfDocumentIds", pdfDocumentIds.ToArray());
            }

            var results = new List<Embedding>();

            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = reader.GetGuid(0);
                    var vectorDocumentId = reader.GetGuid(1);
                    var textContent = reader.GetString(2);
                    var model = reader.GetString(3);
                    var chunkIndex = reader.GetInt32(4);
                    var pageNumber = reader.GetInt32(5);
                    var roleTags = reader.GetInt32(6);
                    var lang = await ReadLanguageAsync(reader, 8, cancellationToken).ConfigureAwait(false);

                    var placeholderVector = DomainVector.CreatePlaceholder(queryVector.Dimensions);
                    var embedding = new Embedding(
                        id: id,
                        vectorDocumentId: vectorDocumentId,
                        textContent: textContent,
                        vector: placeholderVector,
                        model: model,
                        chunkIndex: chunkIndex,
                        pageNumber: Math.Max(1, pageNumber),
                        language: lang,
                        // #4482 column 9: the English translation of a chunk of a non-English PDF.
                        isTranslation: reader.GetBoolean(9),
                        roleTags: roleTags);

                    results.Add(embedding);
                }
            }

            _logger.LogInformation(
                "pgvector multi-game search returned {ResultCount} results for gameIds=[{GameIds}] (minScore={MinScore}, topK={TopK})",
                results.Count, string.Join(",", gameIds), minScore, topK);

            return results;
        }
    }

    public async Task IndexBatchAsync(
        List<Embedding> embeddings,
        CancellationToken cancellationToken = default)
    {
        if (embeddings is not { Count: > 0 })
            return;

        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        // Resolve game_id from vector_documents table via the embedding's VectorDocumentId.
        // All embeddings in a batch typically share the same VectorDocumentId.
        var vectorDocumentIds = embeddings.Select(e => e.VectorDocumentId).Distinct().ToList();
        var gameIdLookup = new Dictionary<Guid, Guid>();

        var lookupCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (lookupCmd.ConfigureAwait(false))
        {
            // Resolve game_id for embeddings: prefer SharedGameId (for RAG search by shared game),
            // fall back to GameId. NB: the legacy LEFT JOIN to the 'games' table was removed
            // after Phase 2d (#1345) dropped that table; resolution now relies on the modern
            // vd.shared_game_id column populated by post-Phase 2d ingestion, with a defensive
            // fallback to vd.GameId for legacy rows.
            //
            // #4244: and to vd."PrivateGameId" for the PDF of a private game, whose two other
            // columns are null. pgvector_embeddings.game_id is ONE id with NO foreign key, shared
            // or private: a deliberate exception to the "a column per kind of game" rule the other
            // tables follow. It is a search index; splitting it would cost a data migration and
            // buy nothing. Do not "fix" it.
            lookupCmd.CommandText = """
                SELECT vd."Id",
                       COALESCE(vd.shared_game_id, vd."GameId", vd."PrivateGameId") AS resolved_game_id
                FROM vector_documents vd
                WHERE vd."Id" = ANY(@ids)
                """;
            lookupCmd.Parameters.AddWithValue("@ids", vectorDocumentIds.ToArray());

            var reader = await lookupCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    gameIdLookup[reader.GetGuid(0)] = reader.GetGuid(1);
                }
            }
        }

        // Use COPY for efficient bulk insert via Npgsql binary import
        var npgsqlConnection = (NpgsqlConnection)connection;

        // Issue #1391: role_tags appended after is_translation in the COPY column list
        // to keep the binary import in sync with PgVectorEmbeddingEntity + EnsureCollectionExistsAsync.
        var writer = await npgsqlConnection.BeginBinaryImportAsync(
            $"COPY {TableName} (id, vector_document_id, game_id, text_content, vector, model, chunk_index, page_number, created_at, lang, source_chunk_id, is_translation, role_tags) FROM STDIN (FORMAT BINARY)",
            cancellationToken).ConfigureAwait(false);
        await using (writer.ConfigureAwait(false))
        {
            foreach (var embedding in embeddings)
            {
                var gameId = gameIdLookup.GetValueOrDefault(embedding.VectorDocumentId);
                if (gameId == Guid.Empty)
                {
                    _logger.LogWarning(
                        "No GameId found for VectorDocumentId={VectorDocumentId}, skipping embedding {EmbeddingId}",
                        embedding.VectorDocumentId, embedding.Id);
                    continue;
                }

                await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.Id, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.VectorDocumentId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(gameId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.TextContent, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(new Pgvector.Vector(embedding.Vector.Values), cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.Model, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.ChunkIndex, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.PageNumber, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.CreatedAt, NpgsqlDbType.TimestampTz, cancellationToken).ConfigureAwait(false);

                // Language metadata
                await writer.WriteAsync(embedding.Language ?? "en", NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                if (embedding.SourceChunkId.HasValue)
                    await writer.WriteAsync(embedding.SourceChunkId.Value, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                else
                    await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(embedding.IsTranslation, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);

                // Issue #1391: denormalized RoleTags (mirrors text_chunks.role_tags for SourceChunkId).
                await writer.WriteAsync(embedding.RoleTags, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
            }

            await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation(
            "Indexed {Count} embeddings into pgvector for vectorDocumentId={VectorDocumentId}",
            embeddings.Count, embeddings[0].VectorDocumentId);
    }

    public async Task ReplaceByVectorDocumentIdAsync(
        Guid vectorDocumentId,
        List<Embedding> embeddings,
        CancellationToken cancellationToken = default)
    {
        if (embeddings is not { Count: > 0 })
            return;

        // The id to delete and the id on the new rows come from two places: they must be the same document, or
        // the replacement would delete one document's index and add rows to another's.
        if (embeddings.Exists(e => e.VectorDocumentId != vectorDocumentId))
            throw new ArgumentException(
                "Every embedding must belong to the vector document being replaced.", nameof(embeddings));

        // A transaction already open on the context (a unit of work) is joined, not nested: a second BEGIN on
        // the same connection throws, and the replacement has to follow the outcome of the outer one. It is a
        // transaction of EF, so DbContext.Database.CurrentTransaction sees it; Npgsql runs a command on the
        // connection inside whatever transaction the connection is in, which is what the two calls below rely on.
        if (_context.Database.CurrentTransaction is not null)
        {
            await DeleteByVectorDocumentIdAsync(vectorDocumentId, cancellationToken).ConfigureAwait(false);
            await IndexBatchAsync(embeddings, cancellationToken).ConfigureAwait(false);
            return;
        }

        // #4660: DELETE and COPY in ONE transaction. A COPY that fails at its end (a duplicate key, a bad
        // vector) used to find the old embeddings already gone, and the vector document of a re-indexed PDF
        // stays "completed". This is a transaction of the connection, not of EF: the DbContext runs with a
        // retrying execution strategy, which refuses a user-initiated EF transaction. Left uncommitted,
        // disposing it rolls it back.
        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await DeleteByVectorDocumentIdAsync(vectorDocumentId, cancellationToken).ConfigureAwait(false);
            await IndexBatchAsync(embeddings, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteByVectorDocumentIdAsync(
        Guid vectorDocumentId,
        CancellationToken cancellationToken = default)
    {
        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        var command = (NpgsqlCommand)connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = $"DELETE FROM {TableName} WHERE vector_document_id = @vectorDocumentId";
            command.Parameters.AddWithValue("@vectorDocumentId", vectorDocumentId);

            var deleted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Deleted {DeletedCount} embeddings for vectorDocumentId={VectorDocumentId} from pgvector",
                deleted, vectorDocumentId);
        }
    }

    public async Task DeleteBySourceChunkIdsAsync(
        IReadOnlyList<Guid> sourceChunkIds,
        CancellationToken cancellationToken = default)
    {
        if (sourceChunkIds is null || sourceChunkIds.Count == 0)
        {
            return;
        }

        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        var command = (NpgsqlCommand)connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = $"DELETE FROM {TableName} WHERE source_chunk_id = ANY(@ids)";
            command.Parameters.AddWithValue("@ids", sourceChunkIds.ToArray());

            var deleted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogDebug(
                "Deleted {DeletedCount} embedding(s) for {Count} source chunk id(s) from pgvector",
                deleted, sourceChunkIds.Count);
        }
    }

    public async Task<bool> CollectionExistsAsync(
        Guid gameId,
        CancellationToken cancellationToken = default)
    {
        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        var command = (NpgsqlCommand)connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            // Check if the table exists AND has data for this gameId.
            // In pgvector mode, all games share one table — "collection exists" means
            // the table is present and has at least one embedding for the game.
            command.CommandText = $"""
                SELECT EXISTS (
                    SELECT 1 FROM information_schema.tables
                    WHERE table_schema = 'public'
                      AND table_name = @tableName
                )
                AND EXISTS (
                    SELECT 1 FROM {TableName}
                    WHERE game_id = @gameId
                    LIMIT 1
                )
                """;
            command.Parameters.AddWithValue("@tableName", TableName);
            command.Parameters.AddWithValue("@gameId", gameId);

            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is bool exists && exists;
        }
    }

    public async Task EnsureCollectionExistsAsync(
        Guid gameId,
        int vectorDimension = 768,
        CancellationToken cancellationToken = default)
    {
        var lease = await LeaseConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var leaseDisposal = lease.ConfigureAwait(false);
        var connection = lease.Connection;

        // Enable pgvector extension
        var extCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (extCmd.ConfigureAwait(false))
        {
            extCmd.CommandText = "CREATE EXTENSION IF NOT EXISTS vector";
            await extCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Create table
        var tableCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (tableCmd.ConfigureAwait(false))
        {
            tableCmd.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {TableName} (
                    id UUID PRIMARY KEY,
                    vector_document_id UUID NOT NULL,
                    game_id UUID NOT NULL,
                    text_content TEXT NOT NULL,
                    vector vector({vectorDimension}) NOT NULL,
                    model TEXT NOT NULL,
                    chunk_index INTEGER NOT NULL,
                    page_number INTEGER NOT NULL,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    search_vector tsvector GENERATED ALWAYS AS (to_tsvector('english', text_content)) STORED,
                    lang VARCHAR(5) NOT NULL DEFAULT 'en',
                    source_chunk_id UUID NULL,
                    is_translation BOOLEAN NOT NULL DEFAULT false,
                    -- Issue #1391: denormalized from text_chunks.role_tags so semantic-mode
                    -- hybrid search can boost role-matching chunks without joining.
                    role_tags INTEGER NOT NULL DEFAULT 0
                )
                """;
            await tableCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Create HNSW index for cosine distance
        var indexCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (indexCmd.ConfigureAwait(false))
        {
            indexCmd.CommandText = $"""
                CREATE INDEX IF NOT EXISTS idx_{TableName}_vector_cosine
                ON {TableName}
                USING hnsw (vector vector_cosine_ops)
                WITH (m = 16, ef_construction = 200)
                """;
            await indexCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Create index on game_id for filtering
        var gameIdxCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (gameIdxCmd.ConfigureAwait(false))
        {
            gameIdxCmd.CommandText = $"""
                CREATE INDEX IF NOT EXISTS idx_{TableName}_game_id
                ON {TableName} (game_id)
                """;
            await gameIdxCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Create index on vector_document_id for deletion
        var docIdxCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (docIdxCmd.ConfigureAwait(false))
        {
            docIdxCmd.CommandText = $"""
                CREATE INDEX IF NOT EXISTS idx_{TableName}_vector_document_id
                ON {TableName} (vector_document_id)
                """;
            await docIdxCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Create GIN index on search_vector for full-text search (hybrid search)
        var ftsIdxCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (ftsIdxCmd.ConfigureAwait(false))
        {
            ftsIdxCmd.CommandText = $"""
                CREATE INDEX IF NOT EXISTS idx_{TableName}_search_vector
                ON {TableName}
                USING gin (search_vector)
                """;
            await ftsIdxCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Add search_vector column if table was created before this fix
        var alterCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (alterCmd.ConfigureAwait(false))
        {
            alterCmd.CommandText = $"""
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = '{TableName}' AND column_name = 'search_vector'
                    ) THEN
                        ALTER TABLE {TableName}
                        ADD COLUMN search_vector tsvector
                        GENERATED ALWAYS AS (to_tsvector('english', text_content)) STORED;
                    END IF;
                END $$
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Add language metadata columns if table was created before this fix
        var langColCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (langColCmd.ConfigureAwait(false))
        {
            langColCmd.CommandText = $"""
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = '{TableName}' AND column_name = 'lang'
                    ) THEN
                        ALTER TABLE {TableName}
                        ADD COLUMN lang VARCHAR(5) NOT NULL DEFAULT 'en',
                        ADD COLUMN source_chunk_id UUID NULL,
                        ADD COLUMN is_translation BOOLEAN NOT NULL DEFAULT false;
                    END IF;
                END $$
                """;
            await langColCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Issue #1391: add role_tags column if table was created before this fix.
        // Sync invariant — same column added by AddRoleTagsToPgVectorEmbeddings EF migration.
        var roleTagsColCmd = (NpgsqlCommand)connection.CreateCommand();
        await using (roleTagsColCmd.ConfigureAwait(false))
        {
            roleTagsColCmd.CommandText = $"""
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = '{TableName}' AND column_name = 'role_tags'
                    ) THEN
                        ALTER TABLE {TableName}
                        ADD COLUMN role_tags INTEGER NOT NULL DEFAULT 0;
                    END IF;
                END $$
                """;
            await roleTagsColCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation(
            "Ensured pgvector_embeddings table exists with HNSW index (dimension={Dimension})",
            vectorDimension);
    }

    /// <summary>
    /// Presta la connessione del <c>DbContext</c> per la durata di UN'operazione dell'adattatore, e la restituisce
    /// quando l'operazione finisce (#4662). Prima l'adattatore la apriva a mano e non la richiudeva: restava
    /// occupata fino alla distruzione del contesto, cioè per tutta la richiesta, e una risposta aperta (che dura
    /// quanto la generazione del modello) teneva una connessione del pool per tutto quel tempo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Chiude solo ciò che ha aperto lui. Se la connessione è già aperta (una transazione del contesto, un
    /// chiamante che l'ha aperta, un prestito esterno) non è sua: la lascia com'è, perché chiuderla sotto una
    /// transazione la annullerebbe. Per questo i prestiti annidati (<c>Replace</c> che chiama <c>Delete</c> e
    /// <c>IndexBatch</c>) funzionano: chiude solo il più esterno.
    /// </para>
    /// <para>
    /// Apre la connessione grezza e non usa <c>Database.OpenConnectionAsync</c>: quello passa dalla strategia di
    /// retry del contesto, che rifiuta una transazione aperta dall'utente (vedi <c>UnitOfWork</c>).
    /// </para>
    /// <para>
    /// Presuppone l'uso in sequenza, che per un <c>DbContext</c> e' comunque l'unico lecito (#3786): con due
    /// operazioni in parallelo sullo stesso contesto, la prima che ha aperto chiuderebbe la connessione sotto la
    /// seconda.
    /// </para>
    /// </remarks>
    private async Task<ConnectionLease> LeaseConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State == ConnectionState.Open)
        {
            return new ConnectionLease(connection, opened: false);
        }

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return new ConnectionLease(connection, opened: true);
    }

    /// <summary>La connessione prestata da <see cref="LeaseConnectionAsync"/>; il <c>DisposeAsync</c> la chiude se l'ha aperta il prestito.</summary>
    private sealed class ConnectionLease : IAsyncDisposable
    {
        private readonly bool _opened;

        public ConnectionLease(DbConnection connection, bool opened)
        {
            Connection = connection;
            _opened = opened;
        }

        public DbConnection Connection { get; }

        public ValueTask DisposeAsync() => _opened ? new(Connection.CloseAsync()) : ValueTask.CompletedTask;
    }

    /// <summary>
    /// Reads the <c>lang</c> column, falling back to <c>"en"</c> when it is null (#3740).
    /// The fallback keeps pre-AI-09 rows on the value they already resolved to, so projecting the
    /// column changes what a multilingual corpus reports without changing a monolingual one.
    /// </summary>
    private static async Task<string> ReadLanguageAsync(
        DbDataReader reader,
        int ordinal,
        CancellationToken cancellationToken)
    {
        return await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false)
            ? "en"
            : reader.GetString(ordinal);
    }
}
