using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.Middleware.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// #5368: un posto che una rotta live collega a un account diverso dal chiamante è una <b>proposta</b>: il posto resta un
/// ospite col solo nome finché l'account non accetta dalla notifica (<c>AcceptLiveSeatProposalCommand</c>). Lo usano le
/// due rotte che fanno sedere qualcuno, <c>POST /live-sessions/{id}/players</c> (<c>AddPlayerToLiveSessionCommand</c>) e
/// <c>initialPlayers</c> di <c>POST /live-sessions</c> (<c>CreateLiveSessionCommand</c>). Il chiamante collega sé stesso
/// senza conferma.
/// </summary>
internal static class SeatProposals
{
    /// <summary>
    /// Il codice di un posto il cui account non c'è, o che non si può proporre (#5315, #5368). Il foglio «Chi gioca?» lo
    /// riconosce e rilegge i compagni recenti.
    /// </summary>
    internal const string PlayerNotFoundErrorCode = "player_not_found";

    /// <summary>The foreign key of <c>session_players.user_id</c> to <c>users</c> (InitialCreate).</summary>
    private const string SeatUserForeignKey = "FK_session_players_users_user_id";

    /// <summary>#5368: the foreign key of <c>session_players.proposed_user_id</c> to <c>users</c>.</summary>
    private const string ProposedSeatUserForeignKey = "FK_session_players_users_proposed_user_id";

    /// <summary>
    /// Il controllo che precede ogni proposta, prima di scrivere qualunque cosa: tutti gli account di
    /// <paramref name="userIds"/> devono potersi proporre (<see cref="CanProposeSeatsQuery"/>, il punto in cui #5447 metterà
    /// chi si può proporre). Altrimenti un 422 <see cref="PlayerNotFoundErrorCode"/>, uguale per un id inesistente e per uno
    /// che non si può proporre.
    /// </summary>
    public static async Task EnsureProposableAsync(
        IMediator mediator, Guid proposerId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediator);
        ArgumentNullException.ThrowIfNull(userIds);

        if (userIds.Count == 0)
            return;

        var allowed = await mediator.Send(new CanProposeSeatsQuery(proposerId, userIds), cancellationToken)
            .ConfigureAwait(false);
        if (!allowed)
            throw PlayerNotFound();
    }

    /// <summary>Il 422 di un posto senza un account che lo possa tenere.</summary>
    public static UnprocessableEntityException PlayerNotFound() =>
        new(PlayerNotFoundErrorCode, "A player of the roster has no account that can be seated.");

    /// <summary>
    /// A seat's account was deleted after the check (or after the client read it), and the seat's foreign key, on the
    /// link or on the proposal, refuses the insert. Users are deleted for real (<c>DeleteOwnAccountCommandHandler</c>):
    /// there is no soft delete to read first.
    /// </summary>
    public static bool IsSeatOfAnAccountThatIsGone(DbUpdateException ex) =>
        ex.InnerException is PostgresException pg
        && string.Equals(pg.SqlState, PostgresErrorCodes.ForeignKeyViolation, StringComparison.Ordinal)
        && (string.Equals(pg.ConstraintName, SeatUserForeignKey, StringComparison.Ordinal)
            || string.Equals(pg.ConstraintName, ProposedSeatUserForeignKey, StringComparison.Ordinal));
}
