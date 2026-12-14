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
/// the «@» (<see cref="PlayerDisplayNames.ForPublic"/>). Next to the masked address, which keeps the domain, such a
/// name rebuilt the address. A user whose name is hidden leaves the search by name: found by a part of the address,
/// they would say what the hidden name is. The search by whole address returns them under the neutral name, since
/// the caller knows the address already (#5374).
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

        try
        {
            // #4727: any signed-in user can call this, so it must not be a way to list the addresses of
            // every account. A name is matched partially (what an autocomplete needs); an email is matched
            // only whole, so the caller already has to know the address to find the person. A term with an
            // "@" is an email lookup and never a name search.
            IReadOnlyList<UserProfile> users;
            var byAddress = term.Contains('@', StringComparison.Ordinal);
            if (byAddress)
            {
                var match = await _userProfileRepository.GetByEmailAsync(term, cancellationToken).ConfigureAwait(false);
                users = match is null ? Array.Empty<UserProfile>() : [match];
            }
            else
            {
                users = await _userProfileRepository.SearchByDisplayNameAsync(term, query.MaxResults, cancellationToken).ConfigureAwait(false);
            }

            // The address is masked (j***n@example.com): enough to tell two people of the same name apart,
            // not enough to write to them. The name is one fit to show, or the neutral one (#5333): not the
            // masked address, which AddPlayerDialog would copy into a seat. The hidden names are dropped after
            // the repository's limit, so a search by name can return fewer users than it asked for.
            var results = users
                .Select(u => (User: u, Name: PlayerDisplayNames.ForPublic(u.DisplayName, u.Email, string.Empty)))
                .Where(x => byAddress || x.Name.Length > 0)
                .Select(x => new UserSearchResultDto(
                    Id: x.User.Id.ToString(),
                    DisplayName: x.Name.Length > 0 ? x.Name : PlayerDisplayNames.Player,
                    Email: DataMasking.MaskEmail(x.User.Email)))
                .ToList();

            // The term is not logged: for an email lookup it is somebody's address.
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
}
