using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Models;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// Streaming query for RAG-based Q&amp;A with token-by-token delivery.
/// Returns progressive events: StateUpdate → Citations → Token(s) → Complete
/// CHAT-01: Supports chat context integration via ThreadId
/// Issue #2051: Supports document filtering via DocumentIds
/// </summary>
/// <param name="GameId">The game ID to ask question about</param>
/// <param name="Query">The user's question</param>
/// <param name="ThreadId">Optional chat thread ID for context</param>
/// <param name="DocumentIds">Optional filter by document, as the client names them: <c>VectorDocument.Id</c> (<c>GameDocumentDto.Id</c>). Null or empty = all documents. The pipeline translates them to PDF ids once (#4243)</param>
/// <param name="ResponseStyle">Response style: "concise" (default), "detailed", or "continuation"</param>
/// <param name="Continuation">#4389: the continuation redeemed from its token by the route — the original question and the partial answer — or null</param>
/// <param name="UserId">Authenticated user id — per-game RAG access is enforced against it</param>
/// <param name="UserRole">Authenticated user role (string) — parsed for RAG access (admin bypass)</param>
/// <param name="AcceptLanguage">#4168: the request's Accept-Language header — picks the answer language when the question is too short to tell</param>
/// <param name="ReferencesAttached">#5408: the client shows the references below the answer, so the text writes no page markers</param>
/// <remarks>
/// Issue #4137: <paramref name="UserId"/> and <paramref name="UserRole"/> are REQUIRED.
/// They were optional (Bug B5 added them with defaults), and the handler's access check
/// was therefore conditional on their presence — so an endpoint that simply did not pass
/// them skipped authorization entirely and still compiled. That is what
/// <c>RagDashboardEndpoints</c> did: it built this query with gameId + query only. It was
/// harmless because that route is admin-gated and rule 1 grants admins anyway, which is
/// exactly the problem — the guard held by coincidence, not by construction. Required
/// parameters make "an endpoint that does not invoke the guard" impossible to express,
/// which no test can achieve on its own.
/// </remarks>
internal record StreamQaQuery(
    string GameId,
    string Query,
    Guid UserId,
    string UserRole,
    Guid? ThreadId = null,
    IReadOnlyList<Guid>? DocumentIds = null,
    string? ResponseStyle = null,
    AnswerContinuation? Continuation = null,
    string? AcceptLanguage = null,
    bool ReferencesAttached = false
) : IStreamingQuery<RagStreamingEvent>;
