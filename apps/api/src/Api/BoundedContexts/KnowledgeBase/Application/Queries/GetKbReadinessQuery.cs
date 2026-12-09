using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// Session Flow v2.1 — T3: Pre-session KB readiness probe.
/// Checks whether the Knowledge Base for a given game is ready to power an agent.
/// </summary>
/// <param name="GameId">
/// The user-facing game identifier. This may be either a legacy <c>GameEntity.Id</c>
/// or a <c>SharedGameEntity.Id</c> — the handler resolves both via
/// <c>GameEntity.SharedGameId</c> / <c>GameEntity.Id</c>.
/// </param>
/// <param name="Viewer">
/// For whom the KB must be ready (#5281): only the PDFs the answers read for them count — the public ones and theirs
/// (ADR-101). The requester of the probe; the host when a session is created or its assistant consulted (§9).
/// </param>
internal sealed record GetKbReadinessQuery(Guid GameId, PdfViewer Viewer) : IQuery<KbReadinessDto>;
