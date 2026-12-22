using Api.BoundedContexts.Administration.Application.Queries;
using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.Tests.BoundedContexts.Administration.TestHelpers;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;

namespace Api.Tests.BoundedContexts.Administration.Application.Handlers;

/// <summary>
/// Tests for SearchUsersQueryHandler.
/// Autocomplete searches by display name with a two-character minimum. #4727: the email is never
/// matched partially and never returned whole. #5374: a term with an "@" finds nobody — the lookup of a whole
/// address told any signed-in user whether that address has an account, and gave its id.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
public class SearchUsersQueryHandlerTests
{
    private readonly Mock<IUserProfileRepository> _userProfileRepositoryMock;
    private readonly Mock<ILogger<SearchUsersQueryHandler>> _loggerMock;
    private readonly SearchUsersQueryHandler _handler;

    public SearchUsersQueryHandlerTests()
    {
        _userProfileRepositoryMock = new Mock<IUserProfileRepository>();
        _loggerMock = new Mock<ILogger<SearchUsersQueryHandler>>();
        _handler = new SearchUsersQueryHandler(
            _userProfileRepositoryMock.Object,
            _loggerMock.Object);
    }

    /// <summary>
    /// #5447: the signed-in user searching. Every setup expects it, so a handler that forwarded another id (or none)
    /// would get Moq's empty answer, and the tests that expect users would go red.
    /// </summary>
    private static readonly Guid Searcher = Guid.Parse("5447bbbb-0000-4000-8000-000000000001");

    private void VerifyNothingWasSearched()
    {
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithValidQuery_ReturnsMatchingUsers()
    {
        var users = new List<UserProfile>
        {
            new UserProfileBuilder().WithEmail("john@example.com").WithDisplayName("John Doe").Build(),
        };
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "john", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(users);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "john", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
        result[0].DisplayName.Should().Be("John Doe");
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(Searcher, "john", It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithMultipleMatches_ReturnsAllMatches()
    {
        var users = new List<UserProfile>
        {
            new UserProfileBuilder().WithEmail("admin1@example.com").WithDisplayName("Admin One").WithRole("admin").Build(),
            new UserProfileBuilder().WithEmail("admin2@example.com").WithDisplayName("Admin Two").WithRole("admin").Build(),
            new UserProfileBuilder().WithEmail("admin3@example.com").WithDisplayName("Admin Three").WithRole("admin").Build(),
        };
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "admin", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(users);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "admin", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Count.Should().Be(3);
        result.Should().AllSatisfy(r => r.DisplayName.Should().Contain("Admin"));
    }

    [Fact]
    public async Task Handle_WithMaxResults_PassesTheLimitToTheRepository()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "user", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>
            {
                new UserProfileBuilder().WithDisplayName("User 1").Build(),
                new UserProfileBuilder().WithDisplayName("User 2").Build(),
            });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "user", MaxResults: 2), TestContext.Current.CancellationToken);

        result.Count.Should().Be(2);
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(Searcher, "user", 2, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a")]
    [InlineData(" a ")]
    public async Task Handle_WithEmptyOrTooShortQuery_ReturnsEmptyWithoutSearching(string term)
    {
        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: term, MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        VerifyNothingWasSearched();
    }

    [Fact]
    public async Task Handle_WithNullQuery_ReturnsEmptyWithoutSearching()
    {
        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: null!, MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        VerifyNothingWasSearched();
    }

    [Fact]
    public async Task Handle_WithTwoCharacterQuery_CallsRepository()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "ab", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());

        await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "ab", MaxResults: 10), TestContext.Current.CancellationToken);

        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(Searcher, "ab", It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_TrimsTheTermBeforeSearching()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "anna", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { new UserProfileBuilder().WithDisplayName("Anna").Build() });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "  anna ", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_WithNoMatches_ReturnsEmptyList()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "nonexistent", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "nonexistent", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_RepositoryThrowsException_ReturnsEmptyListAndLogsError()
    {
        var exception = new Exception("Database error");
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "error", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(exception);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "error", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        _loggerMock.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((o, t) => o.ToString()!.Contains("Error searching users")),
                exception,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "test", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());
        using var cts = new CancellationTokenSource();

        await _handler.Handle(new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "test", MaxResults: 10), cts.Token);

        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(Searcher, "test", It.IsAny<int?>(), cts.Token), Times.Once);
    }

    [Fact]
    public async Task Handle_WithResults_LogsResultCount()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "test", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { new UserProfileBuilder().Build(), new UserProfileBuilder().Build() });

        await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "test", MaxResults: 10), TestContext.Current.CancellationToken);

        _loggerMock.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((o, t) => o.ToString()!.Contains("Found 2 users")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    // ---- #4727: the email is not a way to list the accounts ----

    [Fact]
    public async Task Handle_NameSearch_ReturnsTheEmailMaskedNotWhole()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "carla", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>
            {
                new UserProfileBuilder().WithEmail("carla.bianchi@example.com").WithDisplayName("Carla").Build(),
            });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "carla", MaxResults: 10), TestContext.Current.CancellationToken);

        // #5374: the domain is hidden too: a company domain names the organisation.
        result[0].Email.Should().Be("c***@e***.com");
        result[0].Email.Should().NotContain("carla.bianchi").And.NotContain("example");
    }

    // ---- #5374: a term with an «@» finds nobody ----

    [Theory]
    [InlineData("carla.verdi@example.com")]
    [InlineData("CARLA.VERDI@EXAMPLE.COM")]
    [InlineData(" carla.verdi@example.com ")]
    [InlineData("carla@")]
    [InlineData("@example.com")]
    [InlineData("Carla @ casa")]
    [Trait("Issue", "5374")]
    public async Task Handle_TermWithAnAt_FindsNobody_AndSearchesNothing(string term)
    {
        // Any name search answers with Carla, so a term with an «@» that reached the repository would find her. The
        // lookup by whole address is gone from the repository: the name search is the only way left to the users.
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>
            {
                new UserProfileBuilder().WithEmail("carla.verdi@example.com").WithDisplayName("Carla Verdi").Build(),
            });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: term, MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        VerifyNothingWasSearched();
    }

    [Fact]
    public async Task Handle_PartialEmailFragment_IsANameSearchSoItCannotListAddresses()
    {
        // "gmail" has no "@": it goes to the name search only, which does not look at the email column.
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "gmail", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "gmail", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(Searcher, "gmail", It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_TermWithAnAt_IsNotWrittenToTheLogs()
    {
        // A term with an «@» is somebody's address. This holds the logs only: the rule that such a term finds nobody
        // is Handle_TermWithAnAt_FindsNobody_AndSearchesNothing.
        await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "carla@example.com", MaxResults: 10), TestContext.Current.CancellationToken);

        _loggerMock.Verify(
            x => x.Log(
                It.IsAny<LogLevel>(),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((o, t) => o.ToString()!.Contains("carla@example.com")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    // ---- #5333: a name is never the address, nor the part of it before the «@» ----

    [Theory]
    [MemberData(nameof(AnotherUsersName.Names), MemberType = typeof(AnotherUsersName))]
    [Trait("Issue", "5333")]
    public async Task Handle_NameSearch_ReturnsOnlyTheUsersWhoseNameIsFitToShow(string name, bool shown)
    {
        // Found by a part of a hidden name, a user would say what the name is: the address, or the part before the «@».
        var marta = new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(name).Build();
        var luca = new UserProfileBuilder().WithEmail("luca@altrove.it").WithDisplayName("Marta e Luca").Build();
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { marta, luca });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "mar", MaxResults: 10), TestContext.Current.CancellationToken);

        var expected = shown
            ? new[] { (marta.Id.ToString(), name), (luca.Id.ToString(), "Marta e Luca") }
            : new[] { (luca.Id.ToString(), "Marta e Luca") };
        result.Select(r => (r.Id, r.DisplayName)).Should().Equal(expected);
        AnotherUsersName.ShouldShowOnlyAChosenName(result, name, shown);
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_NameSearch_AHiddenMatch_TakesNoPlaceOfTheLimit()
    {
        // Dropped after the limit, a hidden match that sorts first lowered the count of the visible users: probed term
        // after term, the count spelled the hidden name.
        var hidden = new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(AnotherUsersName.LocalPart).Build();
        var visible = new UserProfileBuilder().WithEmail("martina@altrove.it").WithDisplayName("Martina Neri").Build();
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden, visible });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "mar", MaxResults: 1), TestContext.Current.CancellationToken);

        result.Select(r => r.Id).Should().Equal(visible.Id.ToString());
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_NameSearch_StopsAskingWhenTheMatchesRunOut()
    {
        var hidden = new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(AnotherUsersName.LocalPart).Build();
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "mar", MaxResults: 2), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(Searcher, It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_NameSearch_KeepsAskingWhileTheHiddenMatchesFillThePage()
    {
        var firstHidden = new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(AnotherUsersName.LocalPart).Build();
        var secondHidden = new UserProfileBuilder().WithEmail("mario.neri@altrove.it").WithDisplayName("mario.neri").Build();
        var visible = new UserProfileBuilder().WithEmail("martina@altrove.it").WithDisplayName("Martina Neri").Build();
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { firstHidden });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { firstHidden, secondHidden });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 4, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { firstHidden, secondHidden, visible });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "mar", MaxResults: 1), TestContext.Current.CancellationToken);

        result.Select(r => r.Id).Should().Equal(visible.Id.ToString());
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(Searcher, It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_NameSearch_ReturnsNoMoreThanTheLimit_WhenARoundBringsMore()
    {
        var hidden = new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(AnotherUsersName.LocalPart).Build();
        var first = new UserProfileBuilder().WithEmail("martina@altrove.it").WithDisplayName("Martina Neri").Build();
        var second = new UserProfileBuilder().WithEmail("marco@altrove.it").WithDisplayName("Marco Bianchi").Build();
        var third = new UserProfileBuilder().WithEmail("marisa@altrove.it").WithDisplayName("Marisa Verdi").Build();
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden, first });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync(Searcher, "mar", 4, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden, first, second, third });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearcherId: Searcher, SearchQuery: "mar", MaxResults: 2), TestContext.Current.CancellationToken);

        result.Select(r => r.Id).Should().Equal(first.Id.ToString(), second.Id.ToString());
    }
}
