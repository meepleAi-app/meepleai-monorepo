

#pragma warning disable MA0048 // File name must match type name - Contains related Request/Response DTOs
namespace Api.BoundedContexts.KnowledgeBase.Application.DTOs;

/// <summary>
/// DTO for chat thread information.
/// </summary>
internal record ChatThreadDto(
    Guid Id,
    Guid UserId,
    Guid? GameId, // il gioco del thread, del catalogo o privato
    Guid? PrivateGameId, // #4244: valorizzato (uguale a GameId) quando il gioco è privato
    Guid? AgentId, // Issue #2030 - Track which agent was used
    string? Title,
    string Status,
    DateTime CreatedAt,
    DateTime LastMessageAt,
    int MessageCount,
    IReadOnlyList<ChatMessageDto> Messages,
    string? AgentType = null // Issue #4362
);

/// <summary>
/// DTO for chat message.
/// Enhanced to support update/delete operations (Issue #1184).
/// </summary>
internal record ChatMessageDto(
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
    // Issue #4362: Agent metadata
    string? AgentType = null,
    float? Confidence = null,
    string? CitationsJson = null,
    int? TokenCount = null,
    // #4168 (ADR-095 D2): versione del profilo e lingua della risposta
    Guid? ProfileVersionId = null,
    string? Language = null,
    // #5367 (D2): where in the manual an answer comes from. An empty list for a question and for an answer saved
    // without sources; null only where a handler builds the message by hand (the shared view of a thread).
    IReadOnlyList<ChatMessageReferenceDto>? References = null
);

/// <summary>
/// #5367 (D2): a place in a manual an answer refers to. A pointer and nothing of the text: the page opens through the
/// PDF the reader is allowed to download.
/// </summary>
/// <param name="PdfId">The PDF of the manual.</param>
/// <param name="Page">The 1-based page, or null when the passage has no known page.</param>
internal record ChatMessageReferenceDto(Guid PdfId, int? Page);

/// <summary>
/// DTO for creating a chat thread.
/// </summary>
internal record CreateChatThreadRequest(
    Guid? GameId = null,
    Guid? PrivateGameId = null,
    string? Title = null,
    string? InitialMessage = null,
    Guid? AgentId = null,
    string? AgentType = null, // Issue #4362
    List<Guid>? SelectedKnowledgeBaseIds = null  // VectorDocument IDs to use for RAG
);

/// <summary>
/// DTO for adding a message to thread.
/// </summary>
internal record AddMessageRequest(
    string Content,
    string Role,
    // #4168: dal completamento dello stream, per una risposta della pipeline
    Guid? ProfileVersionId = null,
    string? Language = null
);

/// <summary>
/// #5231: the whole answer of the assistant after «Continua», as the bubble shows it.
/// </summary>
internal record ReplaceAssistantAnswerRequest(string Content);

/// <summary>
/// DTO for a paginated list of chat threads (Issue #4362).
/// </summary>
internal record ChatThreadListDto(
    IReadOnlyList<ChatThreadDto> Threads,
    int TotalCount,
    int Page,
    int PageSize
);

/// <summary>
/// DTO for summary-level thread info (no messages) used in listings (Issue #4362).
/// </summary>
internal record ChatThreadSummaryDto(
    Guid Id,
    Guid UserId,
    Guid? GameId,
    Guid? AgentId,
    string? Title,
    string Status,
    DateTime CreatedAt,
    DateTime LastMessageAt,
    int MessageCount,
    string? AgentType = null
);
