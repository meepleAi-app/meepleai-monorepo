using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to retrieve the games of a user's library that have at least one KB-linked rulebook (via EntityLink), among the
/// PDFs that user may read and active for RAG. Used by the chat selection screen to show which games are ready for AI
/// chat: ready means a searchable index (#5288), not the PDF's processing state.
/// </summary>
internal record GetGamesWithKbQuery(Guid UserId) : IQuery<IReadOnlyList<GameWithKbDto>>;
