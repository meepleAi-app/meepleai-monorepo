using Api.BoundedContexts.Administration.Application.Queries;
using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.Infrastructure.Security;
using Api.Models;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Validation;

namespace Api.BoundedContexts.Administration.Application.Queries;

/// <summary>
/// Handler for SearchUsersQuery.
/// Uses IUserProfileRepository to search users for autocomplete scenarios.
/// <para>
/// #5333: any signed-in user calls it, so a name never is, or holds, the user's address, nor is the part of it before
/// the «@» (<see cref="PlayerDisplayNames.ForPublic"/>). Next to the masked address such a name rebuilt the address.
/// A user whose name is hidden leaves the search by name: found by a part of the address, they would say what the
/// hidden name is.
/// </para>
/// <para>
/// #5374: a term with an «@» finds nobody. It used to look up that whole address, which told any signed-in user,
/// silently and at 600 requests a minute, whether the address has an account, and gave its id. The night wizard
/// invites by email instead, which tells nothing. The address shown is masked domain included
/// (<see cref="DataMasking.MaskEmailForDisplay"/>), and the repository leaves the generated names and the accounts
/// that are not active out of a partial match.
/// </para>
/// </summary>
internal class SearchUsersQueryHandler : IQueryHandler<SearchUsersQuery, IReadOnlyList<UserSearchResultDto>>
{
    private readonly IUserProfileRepository _userProfileRepository;
    private readonly ILogger<SearchUsersQueryHandler> _logger;

    public SearchUsersQueryHandler(
        IUserProfileRepository userProfileRepository,
        ILogger<SearchUsersQueryHandler> logger)
    {
        _userProfileRepository = userProfileRepository ?? throw new ArgumentNullException(nameof(userProfileRepository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<UserSearchResultDto>> Handle(SearchUsersQuery query, CancellationToken cancellationToken)
    {
        var term = query.SearchQuery?.Trim() ?? string.Empty;

        // Return empty list for short queries
        if (term.Length < 2)
        {
            return Array.Empty<UserSearchResultDto>();
        }

        // #5374: a term with an «@» may be an address, and the search does not say whether an address has an
        // account: it is answered empty, without reading anything. The cost: a chosen name such as «Carla @ casa» is
        // found by its other words only.
        if (term.Contains('@', StringComparison.Ordinal))
        {
            return Array.Empty<UserSearchResultDto>();
        }

        try
        {
            // #4727: any signed-in user can call this, so it must not be a way to list the addresses of every
            // account. Only the name is matched, partially (what an autocomplete needs).
            //
            // The address is masked (j***@e***.com): enough to tell two people of the same name apart, not enough
            // to write to them. The name is one fit to show (#5333): not the masked address, which AddPlayerDialog
            // would copy into a seat.
            var results = await SearchByNameAsync(query.SearcherId, term, query.MaxResults, cancellationToken).ConfigureAwait(false);

            // The term is not logged: it may be somebody's name.
            _logger.LogInformation("Found {Count} users matching a user search", results.Count);
            return results;
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // HANDLER BOUNDARY: QUERY HANDLER PATTERN - CQRS query boundary
        // Generic catch handles unexpected infrastructure failures (DB, network)
        // to prevent exception propagation to API layer. Returns empty result on failure.
#pragma warning restore S125
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching users");
            return Array.Empty<UserSearchResultDto>();
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// The users whose name holds <paramref name="term"/> and is fit to show, up to <paramref name="maxResults"/>.
    /// </summary>
    /// <remarks>
    /// #5333: the hidden names are dropped before the limit, not after it. A hidden match that took a place of the
    /// limit lowered the count of the visible users, and that count, probed term after term, spelled the hidden name.
    /// The repository is asked for a longer start of the same order until it holds the limit's visible users or the
    /// matches run out.
    /// </remarks>
    private async Task<List<UserSearchResultDto>> SearchByNameAsync(Guid searcherId, string term, int maxResults, CancellationToken cancellationToken)
    {
        var take = Math.Max(maxResults, 1);
        while (true)
        {
            var users = await _userProfileRepository.SearchByDisplayNameAsync(searcherId, term, take, cancellationToken).ConfigureAwait(false);
            var visible = users
                .Select(u => (User: u, Name: NameToShow(u)))
                .Where(x => x.Name.Length > 0)
                .Select(x => ToResult(x.User, x.Name))
                .ToList();

            if (visible.Count >= maxResults || users.Count < take)
            {
                return visible.Take(maxResults).ToList();
            }

            take = take > int.MaxValue / 2 ? int.MaxValue : take * 2;
        }
    }

    /// <summary>The user's name fit to show anyone (<see cref="PlayerDisplayNames.ForPublic"/>), or empty.</summary>
    private static string NameToShow(UserProfile user) =>
        PlayerDisplayNames.ForPublic(user.DisplayName, user.Email, string.Empty);

    private static UserSearchResultDto ToResult(UserProfile user, string name) =>
        new(Id: user.Id.ToString(), DisplayName: name, Email: DataMasking.MaskEmailForDisplay(user.Email));
}
