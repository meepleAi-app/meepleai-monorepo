using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.SharedKernel.Domain.Enums;

namespace Api.SharedKernel.Infrastructure.Persistence;

/// <summary>
/// #5447: who an account can reach by name — the one place of the rule. <c>GET /users/search</c> shows only these
/// accounts (<c>UserProfileRepository.SearchByDisplayNameAsync</c>), and a seat of a live game is proposed only to them
/// (<c>CanProposeSeatsQueryHandler</c>, #5368): a proposal to anyone else is the 422 <c>player_not_found</c> of an id
/// that does not exist.
/// <para>
/// The decision of 2026-12-21. An account is reachable by the caller if it is active, is not the caller, and either
/// turned on «they can find me by name» (<c>users.FindableByName</c>, off by default), or already played with the caller
/// at a table <b>both</b> agreed to:
/// <list type="bullet">
///   <item>a night where both are seated: the organizer, an RSVP <c>Accepted</c>, an email guest <c>Accepted</c> on their
///     own address (the binding of <c>GameNightInvitationQueries.AcceptedBy</c>, #4759). The seats of #5497, computed
///     from these rows;</item>
///   <item>a live game where both consented: its creator, or an active seat linked with the account's consent
///     (<c>session_players.consented_at</c>: an accepted proposal, or the account linking itself).</item>
/// </list>
/// A relation written by one side alone does not count, or anyone could make one to find a user: an RSVP
/// <c>Pending</c>, <c>Declined</c> or <c>Maybe</c> (the organizer writes the row), a seat proposed and not accepted, a seat
/// linked without consent (every seat linked to another account before #5368, and the ones an internal sender links
/// today), a member of an AgentMemory group (anyone adds anyone).
/// </para>
/// <para>
/// Everything is one query on the database: the caller's tables bound the mates (their nights, their live games), and
/// the candidate accounts are filtered by it before any limit. Nothing is loaded in memory.
/// </para>
/// <para>
/// Here and not in a bounded context because it reads two of them (Authentication's users, GameManagement's tables)
/// for two others (Administration's search, GameManagement's proposals), like <see cref="LinkedAccounts"/>.
/// </para>
/// </summary>
internal static class PlayerFindability
{
    private const string ActiveAccount = nameof(UserAccountStatus.Active);
    private const string AcceptedRsvp = nameof(RsvpStatus.Accepted);
    private const string AcceptedInvitation = nameof(GameNightInvitationStatus.Accepted);

    /// <summary>
    /// The ids of the accounts <paramref name="callerId"/> can find by name and propose a seat to. Composable: the
    /// callers put it in their own query (<c>findable.Contains(u.Id)</c>), and it is translated as a subquery.
    /// </summary>
    public static IQueryable<Guid> FindableBy(MeepleAiDbContext db, Guid callerId)
    {
        ArgumentNullException.ThrowIfNull(db);

        var mates = PlayedWith(db, callerId);
        return db.Users
            .Where(u => u.Id != callerId
                && u.Status == ActiveAccount
                && (u.FindableByName || mates.Contains(u.Id)))
            .Select(u => u.Id);
    }

    /// <summary>
    /// The accounts that sat at a table with <paramref name="callerId"/>, with the consent of both: the nights and the
    /// live games of the class summary. May hold the caller and duplicates; <see cref="FindableBy"/> reads it with
    /// <c>Contains</c>.
    /// </summary>
    internal static IQueryable<Guid> PlayedWith(MeepleAiDbContext db, Guid callerId)
    {
        ArgumentNullException.ThrowIfNull(db);

        var nightSeats = NightSeats(db);
        var callerNights = nightSeats.Where(s => s.UserId == callerId).Select(s => s.TableId);
        var nightMates = nightSeats.Where(s => callerNights.Contains(s.TableId)).Select(s => s.UserId);

        var liveSeats = LiveSeats(db);
        var callerGames = liveSeats.Where(s => s.UserId == callerId).Select(s => s.TableId);
        var liveMates = liveSeats.Where(s => callerGames.Contains(s.TableId)).Select(s => s.UserId);

        return nightMates.Concat(liveMates);
    }

    /// <summary>
    /// One account seated at one table: a night, or a live game. Set with an initializer, not a constructor: EF composes
    /// a query on the members of an initializer (the <c>Where</c> on <see cref="UserId"/> after the <c>Concat</c>), not on
    /// the parameters of a constructor.
    /// </summary>
    private sealed class Seat
    {
        public Guid TableId { get; init; }
        public Guid UserId { get; init; }
    }

    /// <summary>
    /// Who sits at each night: the organizer, an RSVP <c>Accepted</c>, and an email guest whose invitation is
    /// <c>Accepted</c>, answered by an account <em>and addressed to that account's own email</em> (#4759: a forwarded link
    /// answers, it does not seat). The users' addresses are stored lower case and trimmed by the <c>Email</c> value object,
    /// the invitations' through <c>GameNightGuestEmailOptOut.Normalize</c>; <c>lower(btrim(...))</c> on the account's side
    /// is the same on those ASCII addresses, and is there for a row written around the value object.
    /// </summary>
    private static IQueryable<Seat> NightSeats(MeepleAiDbContext db)
    {
        // #5515: a night whose organizer deleted their account seats no organizer.
        var organizers = db.GameNightEvents
            .Where(n => n.OrganizerId != null)
            .Select(n => new Seat { TableId = n.Id, UserId = n.OrganizerId!.Value });

        var accepted = db.GameNightRsvps
            .Where(r => r.Status == AcceptedRsvp)
            .Select(r => new Seat { TableId = r.EventId, UserId = r.UserId });

#pragma warning disable CA1304, CA1311, CA1862, MA0011 // Trim().ToLower() is EF-translated to SQL lower(btrim(email)), never run in-process
        var emailGuests = db.GameNightInvitations
            .Where(i => i.Status == AcceptedInvitation && i.RespondedByUserId != null)
            .Join(
                db.Users,
                i => i.RespondedByUserId,
                u => (Guid?)u.Id,
                (i, u) => new { i.GameNightId, UserId = u.Id, InvitationEmail = i.Email, AccountEmail = u.Email })
            .Where(x => x.InvitationEmail == x.AccountEmail.Trim().ToLower())
            .Select(x => new Seat { TableId = x.GameNightId, UserId = x.UserId });
#pragma warning restore CA1304, CA1311, CA1862, MA0011

        return organizers.Concat(accepted).Concat(emailGuests);
    }

    /// <summary>
    /// Who consented to each live game: its creator (who linked themselves, and needs no seat to count), and every
    /// active seat linked with its account's consent (<c>consented_at</c>). A seat proposed and not accepted is not linked
    /// (its account is in <c>proposed_user_id</c>); a seat linked without consent has no <c>consented_at</c>.
    /// </summary>
    private static IQueryable<Seat> LiveSeats(MeepleAiDbContext db)
    {
        var creators = db.LiveGameSessions
            .Where(s => s.CreatedByUserId != null)
            .Select(s => new Seat { TableId = s.Id, UserId = s.CreatedByUserId!.Value });

        var consented = db.SessionPlayers
            .Where(p => p.IsActive && p.UserId != null && p.ConsentedAt != null)
            .Select(p => new Seat { TableId = p.LiveGameSessionId, UserId = p.UserId!.Value });

        return creators.Concat(consented);
    }
}
