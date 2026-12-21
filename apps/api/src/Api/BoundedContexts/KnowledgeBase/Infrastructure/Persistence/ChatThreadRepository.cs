using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of ChatThread repository.
/// Maps between domain ChatThread entity and ChatThreadEntity persistence model.
/// </summary>
internal class ChatThreadRepository : RepositoryBase, IChatThreadRepository
{
    public ChatThreadRepository(MeepleAiDbContext dbContext, IDomainEventCollector eventCollector)
        : base(dbContext, eventCollector)
    {
    }

    // CA1869: Cache JsonSerializerOptions for better performance
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // #5367 (D9): la chiave di un messaggio cancellato come la scrive MapToPersistence, con le opzioni
    // predefinite: senza spazi, e sempre presente da quando il DTO di persistenza la porta.
    private const string DeletedKeyMarker = "\"IsDeleted\"";
    private const string NotDeletedMessageMarker = "\"IsDeleted\":false";

    public async Task<ChatThread?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var threadEntity = await DbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken).ConfigureAwait(false);

        return threadEntity != null ? MapToDomain(threadEntity) : null;
    }

    public async Task<IReadOnlyList<ChatThread>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            return [];

        var threadEntities = await DbContext.ChatThreads
            .AsNoTracking()
            .Where(t => ids.Contains(t.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return threadEntities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<ChatThread>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var threadEntities = await DbContext.ChatThreads
            .AsNoTracking()
            .OrderByDescending(t => t.LastMessageAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return threadEntities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<ChatThread>> FindByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var threadEntities = await DbContext.ChatThreads
            .AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.LastMessageAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return threadEntities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<ChatThread>> FindByUserIdAndGameIdAsync(Guid userId, Guid gameId, CancellationToken cancellationToken = default)
    {
        var threadEntities = await DbContext.ChatThreads
            .AsNoTracking()
            // #4244: il gioco è nel catalogo oppure privato, in due colonne diverse.
            .Where(t => t.UserId == userId && (t.GameId == gameId || t.PrivateGameId == gameId))
            .OrderByDescending(t => t.LastMessageAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return threadEntities.Select(MapToDomain).ToList();
    }

    public async Task<int> CountByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await DbContext.ChatThreads
            .AsNoTracking()
            .CountAsync(t => t.UserId == userId && t.LiveSessionId == null, cancellationToken) // #4276: il totale dello storico delle chat
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ChatThread>> FindActiveByAgentIdAsync(Guid agentId, CancellationToken cancellationToken = default)
    {
        // "active" means Status != "closed" (see ThreadStatus.IsClosed in the domain)
        var threadEntities = await DbContext.ChatThreads
            .AsNoTracking()
            .Where(t => t.AgentId == agentId && t.Status != "closed")
            .OrderByDescending(t => t.LastMessageAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return threadEntities.Select(MapToDomain).ToList();
    }

    public async Task<ChatThread?> FindByLiveSessionIdAsync(Guid liveSessionId, CancellationToken cancellationToken = default)
    {
        var threadEntity = await DbContext.ChatThreads
            .AsNoTracking()
            .Where(t => t.LiveSessionId == liveSessionId)
            .OrderBy(t => t.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (threadEntity is null)
        {
            return null;
        }

        // Gli eventi della reidratazione li azzera MapToDomain (#4552), come per ogni altra lettura.
        return MapToDomain(threadEntity);
    }

    public async Task<IReadOnlyList<ChatThread>> GetRecentAsync(int limit = 20, CancellationToken cancellationToken = default)
    {
        var threadEntities = await DbContext.ChatThreads
            .AsNoTracking()
            .OrderByDescending(t => t.LastMessageAt)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return threadEntities.Select(MapToDomain).ToList();
    }

    public async Task<(IReadOnlyList<ChatThread> Items, int TotalCount)> FindByUserIdFilteredAsync(
        Guid userId,
        Guid? gameId = null,
        string? agentType = null,
        string? status = null,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var query = DbContext.ChatThreads
            .AsNoTracking()
            // #4276: il thread dell'assistente in partita vive nella pagina della sessione, non
            // nell'elenco delle chat: continuarlo da lì mescolerebbe le due conversazioni.
            .Where(t => t.UserId == userId && t.LiveSessionId == null);

        // Apply filters
        if (gameId.HasValue)
            query = query.Where(t => t.GameId == gameId.Value || t.PrivateGameId == gameId.Value); // #4244

        if (!string.IsNullOrWhiteSpace(agentType))
            query = query.Where(t => t.AgentType == agentType);

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(t => t.Status == status);

        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(t => t.Title != null && t.Title.Contains(search));

        // Get total count before pagination
        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);

        // Apply ordering and pagination
        var threadEntities = await query
            .OrderByDescending(t => t.LastMessageAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var items = threadEntities.Select(MapToDomain).ToList();
        return (items, totalCount);
    }

    public async Task<(IReadOnlyList<ConversationRow> Rows, int TotalCount)> FindConversationsAsync(
        Guid userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        // I tre filtri, nell'ordine:
        // - il thread dell'assistente in partita vive nella pagina della sessione (#4276), e uno vuoto, lasciato da
        //   un primo invio finito in errore, in quota o con «Ferma», non ha niente da riaprire (D4);
        // - almeno un messaggio non cancellato, letto dal testo come lo scrive MapToPersistence. Un messaggio
        //   salvato prima che il DTO avesse la chiave non è cancellato;
        // - il gioco c'è ancora, e la chat del gioco lo apre. Un gioco privato si cancella in modo logico (la cascata
        //   del thread scatta solo su una cancellazione fisica), e il filtro di query di PrivateGames lo esclude. Un
        //   gioco del catalogo chiede in più una voce di libreria del chiamante, in qualunque stato, la lista dei
        //   desideri compresa (#5400): senza, la rotta della chat lo manda a /games/{id}, dove la conversazione non
        //   c'è. Togliere il gioco dalla libreria cancella la voce e lascia i thread: rimesso il gioco, la riga torna.
        // Stanno tutti prima del conteggio, così il totale conta le righe che l'elenco mostra.
        // I giochi del catalogo nella libreria del chiamante: una sottoquery, non una lista letta prima.
        var libraryGameIds = DbContext.UserLibraryEntries
            .Where(e => e.UserId == userId && e.SharedGameId != null)
            .Select(e => e.SharedGameId);

        var query = DbContext.ChatThreads
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.LiveSessionId == null && t.MessagesJson != "[]")
            .Where(t => t.MessagesJson.Contains(NotDeletedMessageMarker) || !t.MessagesJson.Contains(DeletedKeyMarker))
            .Where(t =>
                (t.GameId != null
                    && DbContext.SharedGames.Any(g => g.Id == t.GameId && !g.IsDeleted)
                    && libraryGameIds.Contains(t.GameId))
                || (t.PrivateGameId != null && DbContext.PrivateGames.Any(p => p.Id == t.PrivateGameId)));

        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);

        var skip = (int)Math.Clamp((long)(page - 1) * pageSize, 0, int.MaxValue);
        var threads = await query
            .OrderByDescending(t => t.LastMessageAt)
            .ThenBy(t => t.Id)
            .Skip(skip)
            .Take(pageSize)
            .Select(t => new { t.Id, t.Title, t.LastMessageAt, t.GameId, t.PrivateGameId, t.MessagesJson })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var rows = threads
            .Select(t => new ConversationRow(
                t.Id, t.Title, t.LastMessageAt, t.GameId, t.PrivateGameId, FirstQuestionOf(t.MessagesJson)))
            .ToList();
        return (rows, totalCount);
    }

    /// <summary>
    /// Admin-only: gets all chat threads across users with optional filtering and pagination.
    /// Issue #4917: Admin chat history real data.
    /// </summary>
    public async Task<(IReadOnlyList<IChatThreadRepository.AdminChatSummary> Items, int TotalCount)> GetAllFilteredAsync(
        string? agentType = null,
        DateTime? dateFrom = null,
        DateTime? dateTo = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var query = DbContext.ChatThreads
            .AsNoTracking()
            .Include(t => t.User)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(agentType))
            query = query.Where(t => t.AgentType == agentType);

        if (dateFrom.HasValue)
            query = query.Where(t => t.LastMessageAt >= dateFrom.Value);

        if (dateTo.HasValue)
            query = query.Where(t => t.LastMessageAt <= dateTo.Value);

        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);

        var entities = await query
            .OrderByDescending(t => t.LastMessageAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // Lightweight projection — avoids full MapToDomain + MessagesJson deserialization per row.
        // Only the first 2 messages are parsed for the admin preview (Issue #4917 code review fix).
        var items = entities
            .Select(e =>
            {
                var (msgCount, preview) = ParseMessagesForAdmin(e.MessagesJson, maxPreview: 2);
                return new IChatThreadRepository.AdminChatSummary(
                    Id: e.Id,
                    UserId: e.UserId,
                    AgentType: e.AgentType,
                    MessageCount: msgCount,
                    LastMessageAt: e.LastMessageAt,
                    CreatedAt: e.CreatedAt,
                    UserEmail: e.User?.Email,
                    UserDisplayName: e.User?.DisplayName,
                    PreviewMessages: preview
                );
            })
            .ToList();

        return (items, totalCount);
    }

    public async Task AddAsync(ChatThread thread, CancellationToken cancellationToken = default)
    {
        CollectDomainEvents(thread);
        var threadEntity = MapToPersistence(thread);
        await DbContext.ChatThreads.AddAsync(threadEntity, cancellationToken).ConfigureAwait(false);
    }

    public Task UpdateAsync(ChatThread thread, CancellationToken cancellationToken = default)
    {
        CollectDomainEvents(thread);
        var threadEntity = MapToPersistence(thread);

        // Detach existing tracked entity to avoid conflicts (SPRINT-5 Issue #1142)
        var tracked = DbContext.ChangeTracker.Entries<Api.Infrastructure.Entities.ChatThreadEntity>()
            .FirstOrDefault(e => e.Entity.Id == threadEntity.Id);

        if (tracked != null)
            tracked.State = EntityState.Detached;

        DbContext.ChatThreads.Update(threadEntity);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(ChatThread thread, CancellationToken cancellationToken = default)
    {
        var threadEntity = MapToPersistence(thread);
        DbContext.ChatThreads.Remove(threadEntity);
        return Task.CompletedTask;
    }

    public async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await DbContext.ChatThreads.AnyAsync(t => t.Id == id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Lightweight JSON parse: returns total message count + first N messages for admin preview.
    /// Single-pass over MessagesJson — avoids full MapToDomain overhead for admin listing.
    /// </summary>
    private static (int Count, IReadOnlyList<(string Role, string Content)> Preview)
        ParseMessagesForAdmin(string messagesJson, int maxPreview)
    {
        if (string.IsNullOrWhiteSpace(messagesJson)) return (0, []);
        try
        {
            using var doc = JsonDocument.Parse(messagesJson);
            var all = doc.RootElement.EnumerateArray().ToList();
            var preview = all
                .Take(maxPreview)
                .Select(el =>
                {
                    var role = el.TryGetProperty("Role", out var r) ? r.GetString() ?? "" : "";
                    var content = el.TryGetProperty("Content", out var c) ? c.GetString() ?? "" : "";
                    return (role, content);
                })
                .ToList<(string Role, string Content)>();
            return (all.Count, preview);
        }
        catch (JsonException)
        {
            return (0, []);
        }
    }

    /// <summary>
    /// #5367 (D9): la prima domanda che si vede ancora, cioè il primo messaggio dell'utente non cancellato, o
    /// <c>null</c>. Un testo che non si legge dà <c>null</c>: la riga perde il suo titolo di ripiego, l'elenco no.
    /// </summary>
    internal static string? FirstQuestionOf(string messagesJson)
    {
        try
        {
            var messages = JsonSerializer.Deserialize<List<QuestionProbeDto?>>(messagesJson, s_jsonOptions);
            return messages?
                .FirstOrDefault(m => m is { IsDeleted: false }
                    && string.Equals(m.Role, ChatMessage.UserRole, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(m.Content))
                ?.Content;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Maps persistence entity to domain entity.
    /// Handles legacy data migration for messages without Id/SequenceNumber (Issue #1215).
    /// </summary>
    private static ChatThread MapToDomain(Api.Infrastructure.Entities.ChatThreadEntity entity)
    {
        // Deserialize messages from JSON using flexible DTO that handles both legacy and modern formats
        var messageDtos = JsonSerializer.Deserialize<List<PersistenceChatMessageDto>>(entity.MessagesJson, s_jsonOptions)
            ?? new List<PersistenceChatMessageDto>();

        // ISSUE-1215: Generate stable fallback values for legacy messages and hydrate all fields
        var messages = messageDtos.Select((dto, index) =>
        {
            var message = new ChatMessage(
                content: dto.Content,
                role: dto.Role,
                sequenceNumber: dto.SequenceNumber > 0 ? dto.SequenceNumber : index + 1, // Fallback to index+1
                timestamp: dto.Timestamp,
                id: dto.Id != Guid.Empty ? dto.Id : GenerateStableGuid(entity.Id, dto.Content, dto.Timestamp, index) // Fallback to deterministic GUID
            );

            // Use reflection to hydrate additional fields from persistence (UpdatedAt, IsDeleted, etc.)
            if (dto.UpdatedAt.HasValue)
            {
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.UpdatedAt))?.SetValue(message, dto.UpdatedAt);
            }

            if (dto.IsDeleted)
            {
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.IsDeleted))?.SetValue(message, dto.IsDeleted);
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.DeletedAt))?.SetValue(message, dto.DeletedAt);
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.DeletedByUserId))?.SetValue(message, dto.DeletedByUserId);
            }

            if (dto.IsInvalidated)
            {
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.IsInvalidated))?.SetValue(message, dto.IsInvalidated);
            }

            // Issue #4362: Hydrate agent-specific metadata
            if (dto.AgentType != null || dto.Confidence.HasValue || dto.CitationsJson != null || dto.TokenCount.HasValue)
            {
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.AgentType))?.SetValue(message, dto.AgentType);
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.Confidence))?.SetValue(message, dto.Confidence);
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.CitationsJson))?.SetValue(message, dto.CitationsJson);
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.TokenCount))?.SetValue(message, dto.TokenCount);
            }

            // #4168: versione del profilo e lingua della risposta
            if (dto.ProfileVersionId.HasValue || dto.Language != null)
            {
                message.SetAnswerProvenance(dto.ProfileVersionId, dto.Language);
            }

            // #5367 (D2): da dove viene la risposta. Un messaggio salvato prima non ha la chiave e resta senza. La
            // lettura non lancia mai per un riferimento: uno che non regge (un id vuoto, una voce nulla) si salta, perché
            // un thread illeggibile per un puntatore perderebbe tutta la conversazione.
            if (message.IsAssistantMessage && dto.References is { Count: > 0 })
            {
                message.SetReferences(dto.References
                    .Where(r => r is not null && r.PdfId != Guid.Empty)
                    .Select(r => new AnswerReference(r.PdfId, r.Page)));
            }

            // #4397: la risposta scritta dal turno al posto del modello
            if (dto.FallbackCode != null)
            {
                message.MarkAsFallback(dto.FallbackCode);
            }

            // #4456: il costo del turno. Un messaggio salvato prima non ha la chiave: resta senza costo, non a zero.
            if (dto.CostUsd.HasValue)
            {
                typeof(ChatMessage).GetProperty(nameof(ChatMessage.CostUsd))?.SetValue(message, dto.CostUsd);
            }

            return message;
        }).ToList();

        // Create thread
        var thread = new ChatThread(
            id: entity.Id,
            userId: entity.UserId,
            // #4244: il gioco del thread è quello della colonna valorizzata; al più una lo è.
            gameId: entity.PrivateGameId ?? entity.GameId,
            title: entity.Title,
            agentId: entity.AgentId, // Issue #2030
            agentType: entity.AgentType, // Issue #4362
            liveSessionId: entity.LiveSessionId, // #4276
            gameIsPrivate: entity.PrivateGameId.HasValue
        );

        // Add messages via domain method (but disable Status validation during hydration)
        // We need to restore messages before setting Status to allow closed threads to have messages
        var statusProp = typeof(ChatThread).GetProperty("Status");
        statusProp?.SetValue(thread, ThreadStatus.Active); // Temporarily set to active

        foreach (var message in messages)
        {
            thread.AddMessage(message);
        }

        // Override timestamps and status from DB
        var createdAtProp = typeof(ChatThread).GetProperty("CreatedAt");
        createdAtProp?.SetValue(thread, entity.CreatedAt);

        var lastMessageAtProp = typeof(ChatThread).GetProperty("LastMessageAt");
        lastMessageAtProp?.SetValue(thread, entity.LastMessageAt);

        statusProp?.SetValue(thread, ThreadStatus.From(entity.Status));

        // Issue #5259: Hydrate conversation summary and summarization tracking
        if (!string.IsNullOrEmpty(entity.ConversationSummary))
        {
            var summaryProp = typeof(ChatThread).GetProperty("ConversationSummary");
            summaryProp?.SetValue(thread, entity.ConversationSummary);
        }

        if (entity.LastSummarizedMessageCount > 0)
        {
            var lastSummarizedProp = typeof(ChatThread).GetProperty("LastSummarizedMessageCount");
            lastSummarizedProp?.SetValue(thread, entity.LastSummarizedMessageCount);
        }

        // Hydrate selected KB IDs
        if (!string.IsNullOrEmpty(entity.SelectedKnowledgeBaseIdsJson))
        {
            var kbIdsProp = typeof(ChatThread).GetProperty("SelectedKnowledgeBaseIdsJson");
            kbIdsProp?.SetValue(thread, entity.SelectedKnowledgeBaseIdsJson);
        }

        // La reidratazione passa dal costruttore pubblico e da AddMessage, che sollevano ChatThreadCreatedEvent e un
        // MessageAddedEvent per messaggio. Senza azzerarli, il primo UpdateAsync dopo una lettura riscriveva
        // nell'outbox e nell'audit la creazione del thread e l'intera storia della conversazione. Prima di #4552
        // lo faceva solo GetByLiveSessionIdAsync (#4276); ora vale per ogni lettura.
        thread.ClearDomainEvents();

        return thread;
    }

    /// <summary>
    /// Maps domain entity to persistence entity.
    /// </summary>
    private static Api.Infrastructure.Entities.ChatThreadEntity MapToPersistence(ChatThread domainEntity)
    {
        // Serialize messages to JSON with all fields
        var messageDtos = domainEntity.Messages.Select(m => new PersistenceChatMessageDto(
            Id: m.Id,
            Content: m.Content,
            Role: m.Role,
            Timestamp: m.Timestamp,
            SequenceNumber: m.SequenceNumber,
            UpdatedAt: m.UpdatedAt,
            IsDeleted: m.IsDeleted,
            DeletedAt: m.DeletedAt,
            DeletedByUserId: m.DeletedByUserId,
            IsInvalidated: m.IsInvalidated,
            AgentType: m.AgentType,
            Confidence: m.Confidence,
            CitationsJson: m.CitationsJson,
            TokenCount: m.TokenCount,
            ProfileVersionId: m.ProfileVersionId,
            Language: m.Language,
            FallbackCode: m.FallbackCode,
            CostUsd: m.CostUsd,
            // #5367 (D2): una lista vuota diventa null, e la chiave non si scrive (vedi il campo del DTO).
            References: m.References.Count > 0
                ? m.References.Select(r => new PersistenceReferenceDto(r.PdfId, r.Page)).ToList()
                : null
        )).ToList();

        var messagesJson = JsonSerializer.Serialize(messageDtos);

        return new Api.Infrastructure.Entities.ChatThreadEntity
        {
            Id = domainEntity.Id,
            UserId = domainEntity.UserId,
            // #4244: GameId è una chiave esterna verso shared_games; il gioco privato ha la sua
            // colonna. Entrambe scritte a ogni salvataggio: UpdateAsync riscrive tutta la riga, e una
            // colonna dimenticata qui verrebbe azzerata al primo messaggio.
            GameId = domainEntity.SharedGameId,
            PrivateGameId = domainEntity.PrivateGameId,
            AgentId = domainEntity.AgentId, // Issue #2030
            AgentType = domainEntity.AgentType, // Issue #4362
            LiveSessionId = domainEntity.LiveSessionId, // #4276
            Title = domainEntity.Title,
            Status = domainEntity.Status.Value,
            CreatedAt = domainEntity.CreatedAt,
            LastMessageAt = domainEntity.LastMessageAt,
            MessagesJson = messagesJson,
            ConversationSummary = domainEntity.ConversationSummary, // Issue #5259
            LastSummarizedMessageCount = domainEntity.LastSummarizedMessageCount,
            SelectedKnowledgeBaseIdsJson = domainEntity.SelectedKnowledgeBaseIdsJson
        };
    }

    /// <summary>
    /// Generates a deterministic GUID for legacy messages without IDs.
    /// Uses SHA-256 hash of thread ID + content + timestamp + index to ensure stability.
    /// Same inputs always produce the same GUID (Issue #1215).
    /// </summary>
    private static Guid GenerateStableGuid(Guid threadId, string content, DateTime timestamp, int index)
    {
        var input = $"{threadId}|{content}|{timestamp:O}|{index}";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));

        // Use first 16 bytes of hash as GUID
        var guidBytes = new byte[16];
        Array.Copy(hash, 0, guidBytes, 0, 16);

        // Set version to 5 (SHA-1 name-based) and variant bits per RFC 4122
        guidBytes[7] = (byte)((guidBytes[7] & 0x0F) | 0x50); // Version 5
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80); // Variant bits

        return new Guid(guidBytes);
    }

    // DTO for JSON serialization (internal to repository)
    private sealed record PersistenceChatMessageDto(
        Guid Id,
        string Content,
        string Role,
        DateTime Timestamp,
        int SequenceNumber,
        DateTime? UpdatedAt = null,
        bool IsDeleted = false,
        DateTime? DeletedAt = null,
        Guid? DeletedByUserId = null,
        bool IsInvalidated = false,
        // Issue #4362: Agent-specific metadata
        string? AgentType = null,
        float? Confidence = null,
        string? CitationsJson = null,
        int? TokenCount = null,
        // #4168: versione del profilo e lingua della risposta
        Guid? ProfileVersionId = null,
        string? Language = null,
        // #4397: assente nei messaggi salvati prima, e quindi null
        string? FallbackCode = null,
        // #4456: il costo del turno dell'assistente; assente nei messaggi salvati prima
        decimal? CostUsd = null,
        // #5367 (D2): da dove viene la risposta. Si scrive solo se ce n'è almeno uno: la serializzazione di
        // MapToPersistence usa le opzioni predefinite, che scrivono anche i null, quindi la chiave assente va
        // chiesta qui. Assente anche nei messaggi salvati prima.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<PersistenceReferenceDto>? References = null
    );

    // #5367: il puntatore al manuale, e nient'altro. Mai un frammento del testo nel thread.
    private sealed record PersistenceReferenceDto(Guid PdfId, int? Page);

    // #5367 (D9): di un messaggio, solo ciò che serve a trovare la prima domanda.
    private sealed record QuestionProbeDto(string? Role, string? Content, bool IsDeleted);

}
