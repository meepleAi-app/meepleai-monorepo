using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Repositories;

/// <summary>
/// #5367 (D9): una riga di «Le tue conversazioni». Il gioco è in una delle due colonne, come nel thread; la prima
/// domanda è il titolo di ripiego finché il thread non è rinominato.
/// </summary>
internal sealed record ConversationRow(
    Guid Id,
    string? Title,
    DateTime LastMessageAt,
    Guid? SharedGameId,
    Guid? PrivateGameId,
    string? FirstQuestion);

/// <summary>
/// Repository interface for ChatThread aggregate.
/// </summary>
internal interface IChatThreadRepository : IRepository<ChatThread, Guid>
{
    /// <summary>
    /// Finds threads by user ID.
    /// </summary>
    Task<IReadOnlyList<ChatThread>> FindByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #4469: i thread con questi id, in una sola query. Un id che non esiste non ha voce nel risultato.
    /// </summary>
    Task<IReadOnlyList<ChatThread>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds threads by user ID and game ID.
    /// </summary>
    Task<IReadOnlyList<ChatThread>> FindByUserIdAndGameIdAsync(Guid userId, Guid gameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds all active (non-closed) threads associated with a specific AgentDefinition.
    /// Used by the soft-delete cascade to close threads when an agent is deleted.
    /// Issue #904: SG3 — cascade ChatThread.CloseThread() on agent soft-delete.
    /// </summary>
    Task<IReadOnlyList<ChatThread>> FindActiveByAgentIdAsync(Guid agentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Il thread dell'assistente in partita di una sessione live (#4276), o <c>null</c> al primo turno.
    /// Se due primi turni concorrenti ne hanno creati due, vale il più vecchio.
    /// </summary>
    Task<ChatThread?> FindByLiveSessionIdAsync(Guid liveSessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds recent threads (ordered by last message).
    /// </summary>
    /// <summary>
    /// Counts total threads for a user (for pagination).
    /// </summary>
    Task<int> CountByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChatThread>> GetRecentAsync(int limit = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds threads for a user with filters and pagination (Issue #4362).
    /// </summary>
    Task<(IReadOnlyList<ChatThread> Items, int TotalCount)> FindByUserIdFilteredAsync(
        Guid userId,
        Guid? gameId = null,
        string? agentType = null,
        string? status = null,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// #5367 (D9): le conversazioni dell'utente che si possono riaprire nella chat del gioco, dalla più recente.
    /// Restano fuori i thread vuoti o coi soli messaggi cancellati, quelli dell'assistente in partita, quelli senza
    /// gioco, quelli su un gioco cancellato, del catalogo o privato, e quelli su un gioco del catalogo per cui l'utente
    /// non ha una voce di libreria, in nessuno stato (#5400: la chat lo manda al catalogo). Un gioco privato non chiede
    /// una voce. Il totale conta le stesse righe.
    /// </summary>
    Task<(IReadOnlyList<ConversationRow> Rows, int TotalCount)> FindConversationsAsync(
        Guid userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lightweight read-model for the admin chat history listing.
    /// Avoids full ChatThread domain hydration — only the fields needed for the table + preview.
    /// Issue #4917: Admin chat history real data.
    /// </summary>
    internal record AdminChatSummary(
        Guid Id,
        Guid UserId,
        string? AgentType,
        int MessageCount,
        DateTime LastMessageAt,
        DateTime CreatedAt,
        string? UserEmail,
        string? UserDisplayName,
        IReadOnlyList<(string Role, string Content)> PreviewMessages
    );

    /// <summary>
    /// Admin-only: gets all chat threads across users with lightweight projection (no full MapToDomain).
    /// Issue #4917: Admin chat history real data.
    /// </summary>
    Task<(IReadOnlyList<AdminChatSummary> Items, int TotalCount)> GetAllFilteredAsync(
        string? agentType = null,
        DateTime? dateFrom = null,
        DateTime? dateTo = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default);
}
