using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetMyConversations;

/// <summary>
/// #5367 (D9): le conversazioni dell'utente, una per thread, col loro gioco e dalla più recente. La pagina vale
/// almeno 1 e la dimensione sta fra 1 e 100: il gestore le riporta lì.
/// </summary>
internal sealed record GetMyConversationsQuery(Guid UserId, int Page, int PageSize) : IQuery<ChatConversationListDto>;
