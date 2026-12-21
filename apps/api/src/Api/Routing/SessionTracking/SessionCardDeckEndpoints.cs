using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.Queries;
using Api.Extensions;
using MediatR;

namespace Api.Routing;

/// <summary>
/// Card deck management endpoints (Issue #3343): create deck, shuffle, draw, discard, get decks/hand/discard-pile.
/// </summary>
internal static class SessionCardDeckEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        MapCreateDeckEndpoint(group);
        MapShuffleDeckEndpoint(group);
        MapDrawCardsEndpoint(group);
        MapDiscardCardsEndpoint(group);
        MapGetSessionDecksEndpoint(group);
        MapGetPlayerHandEndpoint(group);
        MapGetDiscardPileEndpoint(group);
    }

    private static void MapCreateDeckEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/decks", async (
            Guid sessionId,
            CreateDeckCommand command,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId)
            {
                return Results.BadRequest(new { error = "Session ID mismatch" });
            }

            // IDOR guard (#3756): l'identita' e' derivata dal principal e sovrascrive qualunque
            // RequestedBy arrivato dal body. L'handler verifica via ISessionAccessGuard che il
            // chiamante sia owner o partecipante registrato della sessione.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/game-sessions/{sessionId}/decks/{result.DeckId}", result);
        })
        .RequireAuthenticatedUser()
        .WithName("CreateDeck")
        .WithTags("SessionTracking", "CardDeck")
        .WithSummary("Create a new deck in the session")
        .Produces(201)
        .Produces(400)
        .Produces(401)
        .Produces(403);
    }

    private static void MapShuffleDeckEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/decks/{deckId:guid}/shuffle", async (
            Guid sessionId,
            Guid deckId,
            ShuffleDeckCommand command,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId || deckId != command.DeckId)
            {
                return Results.BadRequest(new { error = "Session or Deck ID mismatch" });
            }

            // IDOR guard (#3756): l'identita' e' derivata dal principal e sovrascrive qualunque
            // RequestedBy arrivato dal body. L'handler verifica via ISessionAccessGuard che il
            // chiamante sia owner o partecipante registrato della sessione.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("ShuffleDeck")
        .WithTags("SessionTracking", "CardDeck")
        .WithSummary("Shuffle the deck")
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapDrawCardsEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/decks/{deckId:guid}/draw", async (
            Guid sessionId,
            Guid deckId,
            DrawCardsCommand command,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId || deckId != command.DeckId)
            {
                return Results.BadRequest(new { error = "Session or Deck ID mismatch" });
            }

            // IDOR guard (#3756): l'identita' e' derivata dal principal e sovrascrive qualunque
            // RequestedBy arrivato dal body. L'handler verifica via ISessionAccessGuard che il
            // chiamante sia owner o partecipante registrato della sessione.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("DrawSessionCards")
        .WithTags("SessionTracking", "CardDeck")
        .WithSummary("Draw cards from the deck")
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapDiscardCardsEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/decks/{deckId:guid}/discard", async (
            Guid sessionId,
            Guid deckId,
            DiscardCardsCommand command,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId || deckId != command.DeckId)
            {
                return Results.BadRequest(new { error = "Session or Deck ID mismatch" });
            }

            // IDOR guard (#3756): l'identita' e' derivata dal principal e sovrascrive qualunque
            // RequestedBy arrivato dal body. L'handler verifica via ISessionAccessGuard che il
            // chiamante sia owner o partecipante registrato della sessione.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("DiscardCards")
        .WithTags("SessionTracking", "CardDeck")
        .WithSummary("Discard cards from hand")
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapGetSessionDecksEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/game-sessions/{sessionId:guid}/decks", async (
            Guid sessionId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var query = new GetSessionDecksQuery { SessionId = sessionId, RequestedBy = userId };
            var result = await mediator.Send(query, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("GetSessionDecks")
        .WithTags("SessionTracking", "CardDeck")
        .WithSummary("Get all decks in the session")
        .WithDescription("Only the session owner or a registered participant (#5485).")
        .Produces(200)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapGetPlayerHandEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/game-sessions/{sessionId:guid}/decks/{deckId:guid}/hand/{participantId:guid}", async (
            Guid sessionId,
            Guid deckId,
            Guid participantId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var query = new GetPlayerHandQuery
            {
                SessionId = sessionId,
                DeckId = deckId,
                ParticipantId = participantId,
                RequestedBy = userId
            };
            var result = await mediator.Send(query, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("GetPlayerHand")
        .WithTags("SessionTracking", "CardDeck")
        .WithSummary("Get a participant's hand")
        .WithDescription(
            "Only the session owner or a registered participant (#5485). Any of them can read any participant's hand: " +
            "restricting it to the seat's owner is #5491.")
        .Produces(200)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapGetDiscardPileEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/game-sessions/{sessionId:guid}/decks/{deckId:guid}/discard", async (
            Guid sessionId,
            Guid deckId,
            HttpContext httpContext,
            IMediator mediator,
            int limit = 10,
            CancellationToken ct = default) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var query = new GetDiscardPileQuery
            {
                SessionId = sessionId,
                DeckId = deckId,
                Limit = limit,
                RequestedBy = userId
            };
            var result = await mediator.Send(query, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("GetDiscardPile")
        .WithTags("SessionTracking", "CardDeck")
        .WithSummary("Get the discard pile (visible to everyone at the table)")
        .WithDescription("Only the session owner or a registered participant (#5485).")
        .Produces(200)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }
}
