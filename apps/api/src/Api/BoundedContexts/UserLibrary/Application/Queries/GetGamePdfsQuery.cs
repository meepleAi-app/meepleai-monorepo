using Api.BoundedContexts.UserLibrary.Application.DTOs;
using MediatR;

namespace Api.BoundedContexts.UserLibrary.Application.Queries;

/// <summary>
/// Query to get all PDFs associated with a game in user's library.
/// Returns both user-uploaded custom PDFs and shared catalog PDFs.
/// Issue #3152: Game Detail Split View - PDF selector support
/// </summary>
/// <param name="GameId">The game ID (from SharedGameCatalog)</param>
/// <param name="UserId">The user ID requesting PDFs</param>
/// <param name="RequesterIsAdmin">
/// Whether the requester is an admin (#5281): the list gives the PDFs they may download, and an admin may every one of
/// a catalog game.
/// </param>
internal record GetGamePdfsQuery(
    Guid GameId,
    Guid UserId,
    bool RequesterIsAdmin = false
) : IRequest<List<GamePdfDto>>;
