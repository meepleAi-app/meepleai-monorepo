using System.Text.Json;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.BoundedContexts.SharedGameCatalog.Infrastructure.Repositories;

/// <summary>
/// Repository implementation for SharedGameDocument entities.
/// </summary>
internal sealed class SharedGameDocumentRepository : RepositoryBase, ISharedGameDocumentRepository
{

    public SharedGameDocumentRepository(MeepleAiDbContext dbContext, IDomainEventCollector eventCollector)
        : base(dbContext, eventCollector)
    {
    }

    public async Task<SharedGameDocument?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.SharedGameDocuments
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return entity == null ? null : MapToDomain(entity);
    }

    public async Task<IReadOnlyList<SharedGameDocument>> GetBySharedGameIdAsync(
        Guid sharedGameId,
        CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.SharedGameDocuments
            .AsNoTracking()
            .Where(d => d.SharedGameId == sharedGameId)
            .OrderBy(d => d.DocumentType)
            .ThenByDescending(d => d.IsActive)
            .ThenBy(d => d.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<SharedGameDocument>> GetBySharedGameIdAndTypeAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.SharedGameDocuments
            .AsNoTracking()
            .Where(d => d.SharedGameId == sharedGameId && d.DocumentType == (int)documentType)
            .OrderByDescending(d => d.IsActive)
            .ThenBy(d => d.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<SharedGameDocument?> GetActiveDocumentAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.SharedGameDocuments
            .AsNoTracking()
            .FirstOrDefaultAsync(
                d => d.SharedGameId == sharedGameId
                    && d.DocumentType == (int)documentType
                    && d.IsActive,
                cancellationToken)
            .ConfigureAwait(false);

        return entity == null ? null : MapToDomain(entity);
    }

    public async Task<IReadOnlyList<SharedGameDocument>> GetActiveDocumentsAsync(
        Guid sharedGameId,
        CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.SharedGameDocuments
            .AsNoTracking()
            .Where(d => d.SharedGameId == sharedGameId && d.IsActive)
            .OrderBy(d => d.DocumentType)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<SharedGameDocument>> SearchByTagsAsync(
        IEnumerable<string> tags,
        CancellationToken cancellationToken = default)
    {
        var normalizedTags = tags.Select(t => t.ToLowerInvariant()).ToList();

        if (normalizedTags.Count == 0)
        {
            return [];
        }

        // Use PostgreSQL JSONB @> operator for efficient array containment check
        // This leverages the GIN index on tags_json column for O(log n) performance
        // The query finds documents where tags_json array contains ANY of the provided tags
        var sql = """
            SELECT
                id,
                shared_game_id,
                pdf_document_id,
                document_type,
                version,
                is_active,
                tags_json,
                created_at,
                created_by,
                approval_status,
                approved_by,
                approved_at,
                approval_notes
            FROM shared_game_documents
            WHERE document_type = @documentType
              AND tags_json IS NOT NULL
              AND tags_json ?| @searchTags
            ORDER BY created_at DESC
            """;

        var documentTypeParam = new NpgsqlParameter("@documentType", (int)SharedGameDocumentType.Homerule);

        // S3265: NpgsqlDbType uses bitwise combination for array types despite not having [Flags]
        // This is the official Npgsql API pattern for array parameters
#pragma warning disable S3265
        var searchTagsParam = new NpgsqlParameter("@searchTags", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
        {
            Value = normalizedTags.ToArray()
        };
#pragma warning restore S3265

        var entities = await DbContext.SharedGameDocuments
            .FromSqlRaw(sql, documentTypeParam, searchTagsParam)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<bool> VersionExistsAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        string version,
        CancellationToken cancellationToken = default)
    {
        return await DbContext.SharedGameDocuments
            .AsNoTracking()
            .AnyAsync(
                d => d.SharedGameId == sharedGameId
                    && d.DocumentType == (int)documentType
                    && d.Version == version,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddAsync(SharedGameDocument document, CancellationToken cancellationToken = default)
    {
        var entity = MapToEntity(document);
        await DbContext.SharedGameDocuments.AddAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(SharedGameDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        // #5544: the reads are AsNoTracking and map to the domain, so a change made on a document reaches the row
        // only here. It used to be Update(MapToEntity(document)), which marks every column modified: the approval,
        // which the mapper left out, went back to Pending and NULL on every activation. Now the row is loaded
        // tracked and gets the fields the domain can change; the others keep theirs. AsTracking, because the
        // context defaults to NoTracking. The local entries come first: the RAG wizard links a document and
        // approves it in the same scope, and a second instance with that key could not be attached.
        var entity = DbContext.SharedGameDocuments.Local.FirstOrDefault(e => e.Id == document.Id)
            ?? await DbContext.SharedGameDocuments
                .AsTracking()
                .FirstOrDefaultAsync(e => e.Id == document.Id, cancellationToken)
                .ConfigureAwait(false)
            ?? throw new NotFoundException("SharedGameDocument", document.Id.ToString());

        entity.IsActive = document.IsActive;
        entity.TagsJson = SerializeTags(document.Tags);
        entity.ApprovalStatus = (int)document.ApprovalStatus;
        entity.ApprovedBy = document.ApprovedBy;
        entity.ApprovedAt = document.ApprovedAt;
        entity.ApprovalNotes = document.ApprovalNotes;
    }

    public void Remove(SharedGameDocument document)
    {
        var entity = MapToEntity(document);
        DbContext.SharedGameDocuments.Remove(entity);
    }

    public async Task DeactivateOtherVersionsAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        Guid exceptDocumentId,
        CancellationToken cancellationToken = default)
    {
        await DbContext.SharedGameDocuments
            .Where(d => d.SharedGameId == sharedGameId
                && d.DocumentType == (int)documentType
                && d.Id != exceptDocumentId
                && d.IsActive)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(d => d.IsActive, false),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> CountByUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await DbContext.SharedGameDocuments
            .AsNoTracking()
            .CountAsync(d => d.CreatedBy == userId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> IsPdfLinkedToGameAsync(
        Guid sharedGameId,
        Guid pdfDocumentId,
        CancellationToken cancellationToken = default)
    {
        // A PDF is linked to a game via EITHER the curated shared_game_documents join
        // (created by the admin link / RAG wizard / import paths, carrying type/version/
        // approval) OR the denormalized pdf_documents.shared_game_id FK set by the standard
        // /ingest/pdf upload (#2952). The standard upload does not create a join row, so the
        // mechanic-extractor picker — which lists PDFs by pdf_documents.shared_game_id — would
        // otherwise offer PDFs this validator rejects with a 404. Accept both linkage sources
        // so the picker and the validator agree on which (game, pdf) pairs are valid.
        var linkedViaJoin = await DbContext.SharedGameDocuments
            .AsNoTracking()
            .AnyAsync(
                d => d.SharedGameId == sharedGameId && d.PdfDocumentId == pdfDocumentId,
                cancellationToken)
            .ConfigureAwait(false);

        if (linkedViaJoin)
        {
            return true;
        }

        return await DbContext.PdfDocuments
            .AsNoTracking()
            .AnyAsync(
                p => p.Id == pdfDocumentId && p.SharedGameId == sharedGameId,
                cancellationToken)
            .ConfigureAwait(false);
    }

    // Mapping methods

    private static SharedGameDocument MapToDomain(SharedGameDocumentEntity entity)
    {
        var tags = string.IsNullOrEmpty(entity.TagsJson)
            ? null
            : JsonSerializer.Deserialize<List<string>>(entity.TagsJson);

        return new SharedGameDocument(
            entity.Id,
            entity.SharedGameId,
            entity.PdfDocumentId,
            (SharedGameDocumentType)entity.DocumentType,
            entity.Version,
            entity.IsActive,
            tags,
            entity.CreatedAt,
            entity.CreatedBy,
            // #5544: without these a document read back was always Pending, so the domain could not refuse a second
            // approval, and the old Update wrote the defaults over the stored approval.
            (DocumentApprovalStatus)entity.ApprovalStatus,
            entity.ApprovedBy,
            entity.ApprovedAt,
            entity.ApprovalNotes);
    }

    private static string? SerializeTags(IReadOnlyList<string> tags) =>
        tags.Count > 0 ? JsonSerializer.Serialize(tags) : null;

    private static SharedGameDocumentEntity MapToEntity(SharedGameDocument document)
    {
        return new SharedGameDocumentEntity
        {
            Id = document.Id,
            SharedGameId = document.SharedGameId,
            PdfDocumentId = document.PdfDocumentId,
            DocumentType = (int)document.DocumentType,
            Version = document.Version,
            IsActive = document.IsActive,
            TagsJson = SerializeTags(document.Tags),
            CreatedAt = document.CreatedAt,
            CreatedBy = document.CreatedBy,
            ApprovalStatus = (int)document.ApprovalStatus,
            ApprovedBy = document.ApprovedBy,
            ApprovedAt = document.ApprovedAt,
            ApprovalNotes = document.ApprovalNotes
        };
    }
}
