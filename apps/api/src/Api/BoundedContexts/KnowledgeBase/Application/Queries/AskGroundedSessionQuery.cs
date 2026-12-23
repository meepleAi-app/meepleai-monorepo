using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #3390 Slice 2 — grounded, non-streaming RAG answer for the in-session agent.
///
/// KnowledgeBase owns "grounded answer on the rulebook"; SessionTracking (the in-session agent)
/// consumes this capability via <c>IMediator.Send</c> (same cross-BC pattern as
/// <c>CreateSessionCommandHandler</c> → <c>GetKbReadinessQuery</c>), never by injecting a KB
/// service directly (CLAUDE.md DDD rule: "Direct service injection (use MediatR)").
///
/// The turn TEXT (<see cref="Question"/>) is the retrieval query. Retrieval runs under
/// <c>RetrievalPolicy.LiveSession</c> (enhancements OFF, CRAG web-fallback off) exactly like the SSE text path.
/// #5467: the board state extracted from photos, which this query used to put into the prompt, is retired with the
/// vision path.
/// </summary>
/// <param name="GameId">Game whose indexed rulebook is retrieved against.</param>
/// <param name="Question">The turn text — used as the retrieval query. Must be non-empty.</param>
/// <param name="UserId">Resolved user id for copyright-tier gating of citations. Guest →
/// <c>Guid.Empty</c> (most restrictive tier).</param>
/// <param name="Viewer">#5281: whose PDFs the answer may use besides the public ones. The answer goes to the whole
/// table, so it is the host's (decision of 2026-12-09), whoever asks; nobody (<see cref="PdfViewer.PublicOnly"/>) where
/// there is no host to stand for, as the arbiter's verdict.</param>
/// <param name="AgentLanguage">ISO 639-1 language for generation + copyright fallback copy.</param>
/// <param name="ResponseInstructions">Optional instructions for the generation step only (persona and
/// answer format, e.g. the Arbitro's VERDETTO/NOTA), appended to the system prompt. They never reach
/// retrieval: <see cref="Question"/> is also the retrieval query, and a format pasted into it would be
/// embedded and matched against the rulebook (#4751).</param>
internal sealed record AskGroundedSessionQuery(
    Guid GameId,
    string Question,
    Guid UserId,
    PdfViewer Viewer,
    string AgentLanguage = "en",
    string? ResponseInstructions = null) : IQuery<GroundedSessionAnswerDto>;
