using Api.Infrastructure.Entities.SharedGameCatalog;
namespace Api.Infrastructure.Entities;

/// <summary>
/// Tracks which PDF documents have been indexed in pgvector
/// </summary>
public class VectorDocumentEntity
{
    // DDD-PHASE2: Converted to Guid for domain alignment
    public Guid Id { get; set; } = Guid.NewGuid();
    // DDD-PHASE2: Converted to Guid for domain alignment
    public Guid? GameId { get; set; }
    // DDD-PHASE2: Converted to Guid for domain alignment
    public Guid PdfDocumentId { get; set; } // FK to PdfDocumentEntity

    public int ChunkCount { get; set; }
    public int TotalCharacters { get; set; }
    public string IndexingStatus { get; set; } = "pending"; // pending, processing, completed, failed
    public DateTime? IndexedAt { get; set; }

    /// <summary>
    /// Issue #5324: when this index was completed for the first time. <see cref="IndexedAt"/> is the last
    /// completion and moves with every reindex, retry and re-embedding; this one is written once, by the
    /// first writer that completes the index (<c>??=</c>), and it is what «new this week» reads. A RAG
    /// import carries it from the export.
    /// </summary>
    public DateTime? FirstIndexedAt { get; set; }

    public string? IndexingError { get; set; }

    // Embeddings metadata
    // NOTE: These defaults will be overridden by PdfIndexingService with actual values from EmbeddingService
    public string EmbeddingModel { get; set; } = "nomic-embed-text";
    public int EmbeddingDimensions { get; set; } = 768;

    // Domain metadata (JSON string for flexible metadata storage)
    public string? Metadata { get; set; }

    // Cross-BC reference to SharedGameCatalog (Issue #4921: admin KB cards)
    public Guid? SharedGameId { get; set; }

    /// <summary>
    /// Issue #4244: il gioco PRIVATO del PDF indicizzato, quando il PDF è di un gioco privato. In
    /// quel caso <see cref="GameId"/> resta null, perché è una chiave esterna verso
    /// <c>shared_games</c>. È da qui che gli embedding prendono il loro <c>game_id</c>.
    /// </summary>
    public Guid? PrivateGameId { get; set; }

    // Navigation properties
    public SharedGameEntity Game { get; set; } = default!;
    public PdfDocumentEntity PdfDocument { get; set; } = default!;
}
