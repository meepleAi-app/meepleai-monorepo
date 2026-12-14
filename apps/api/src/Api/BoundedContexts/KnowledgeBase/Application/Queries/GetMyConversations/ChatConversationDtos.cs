using Api.SharedKernel.Domain.Covers;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetMyConversations;

/// <summary>
/// #5367 (D9): una pagina di «Le tue conversazioni», con la pagina e la dimensione servite davvero.
/// </summary>
internal sealed record ChatConversationListDto(
    IReadOnlyList<ChatConversationDto> Items,
    int TotalCount,
    int Page,
    int PageSize);

/// <summary>
/// Una conversazione dell'elenco. Il titolo da mostrare è <see cref="Title"/>, dato con Rinomina, altrimenti
/// <see cref="FirstQuestion"/>.
/// </summary>
internal sealed record ChatConversationDto(
    Guid Id,
    string? Title,
    string? FirstQuestion,
    DateTime LastMessageAt,
    ChatConversationGameDto Game);

/// <summary>
/// Il gioco di una conversazione, del catalogo o privato. La tinta arriva come nome, e il client non calcola niente.
/// </summary>
internal sealed record ChatConversationGameDto(
    Guid Id,
    bool IsPrivate,
    string Title,
    GameTint Tint,
    string? CoverUrl);
