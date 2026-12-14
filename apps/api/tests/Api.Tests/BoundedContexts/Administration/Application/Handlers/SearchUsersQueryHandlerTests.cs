using Api.BoundedContexts.Administration.Application.Queries;
using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.Tests.BoundedContexts.Administration.TestHelpers;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;
using Api.SharedKernel.Domain.Validation;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;

namespace Api.Tests.BoundedContexts.Administration.Application.Handlers;

/// <summary>
/// Tests for SearchUsersQueryHandler.
/// Autocomplete searches by display name with a two-character minimum. #4727: the email is never
/// matched partially and never returned whole — a term with an "@" is a lookup of exactly that address.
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

    private void VerifyNothingWasSearched()
    {
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _userProfileRepositoryMock.Verify(
            r => r.GetByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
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
            .Setup(r => r.SearchByDisplayNameAsync("john", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(users);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "john", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
        result[0].DisplayName.Should().Be("John Doe");
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync("john", It.IsAny<int?>(), It.IsAny<CancellationToken>()),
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
            .Setup(r => r.SearchByDisplayNameAsync("admin", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(users);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "admin", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Count.Should().Be(3);
        result.Should().AllSatisfy(r => r.DisplayName.Should().Contain("Admin"));
    }

    [Fact]
    public async Task Handle_WithMaxResults_PassesTheLimitToTheRepository()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("user", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>
            {
                new UserProfileBuilder().WithDisplayName("User 1").Build(),
                new UserProfileBuilder().WithDisplayName("User 2").Build(),
            });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "user", MaxResults: 2), TestContext.Current.CancellationToken);

        result.Count.Should().Be(2);
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync("user", 2, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a")]
    [InlineData(" a ")]
    public async Task Handle_WithEmptyOrTooShortQuery_ReturnsEmptyWithoutSearching(string term)
    {
        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: term, MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        VerifyNothingWasSearched();
    }

    [Fact]
    public async Task Handle_WithNullQuery_ReturnsEmptyWithoutSearching()
    {
        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: null!, MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        VerifyNothingWasSearched();
    }

    [Fact]
    public async Task Handle_WithTwoCharacterQuery_CallsRepository()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("ab", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());

        await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "ab", MaxResults: 10), TestContext.Current.CancellationToken);

        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync("ab", It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_TrimsTheTermBeforeSearching()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("anna", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { new UserProfileBuilder().WithDisplayName("Anna").Build() });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "  anna ", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_WithNoMatches_ReturnsEmptyList()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("nonexistent", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "nonexistent", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_RepositoryThrowsException_ReturnsEmptyListAndLogsError()
    {
        var exception = new Exception("Database error");
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("error", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(exception);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "error", MaxResults: 10), TestContext.Current.CancellationToken);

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
            .Setup(r => r.SearchByDisplayNameAsync("test", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());
        using var cts = new CancellationTokenSource();

        await _handler.Handle(new SearchUsersQuery(SearchQuery: "test", MaxResults: 10), cts.Token);

        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync("test", It.IsAny<int?>(), cts.Token), Times.Once);
    }

    [Fact]
    public async Task Handle_WithResults_LogsResultCount()
    {
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("test", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { new UserProfileBuilder().Build(), new UserProfileBuilder().Build() });

        await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "test", MaxResults: 10), TestContext.Current.CancellationToken);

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
            .Setup(r => r.SearchByDisplayNameAsync("carla", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>
            {
                new UserProfileBuilder().WithEmail("carla.bianchi@example.com").WithDisplayName("Carla").Build(),
            });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "carla", MaxResults: 10), TestContext.Current.CancellationToken);

        result[0].Email.Should().Be("c***i@example.com");
        result[0].Email.Should().NotContain("carla.bianchi");
    }

    [Fact]
    public async Task Handle_WholeEmail_LooksUpThatAddressAndNeverSearchesNames()
    {
        var carla = new UserProfileBuilder().WithEmail("carla.verdi@example.com").WithDisplayName("Carla").Build();
        _userProfileRepositoryMock
            .Setup(r => r.GetByEmailAsync("carla.verdi@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(carla);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "carla.verdi@example.com", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
        result[0].DisplayName.Should().Be("Carla");
        result[0].Email.Should().Be("c***i@example.com");
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WholeEmailOfNobody_ReturnsEmpty()
    {
        _userProfileRepositoryMock
            .Setup(r => r.GetByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserProfile?)null);

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "nessuno@example.com", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_PartialEmailFragment_IsANameSearchSoItCannotListAddresses()
    {
        // "gmail" has no "@": it goes to the name search only, which does not look at the email column.
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("gmail", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile>());

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "gmail", MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        _userProfileRepositoryMock.Verify(
            r => r.GetByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UserWithoutDisplayName_IsShownByTheNeutralNameNotAnEmptyName()
    {
        // The client schema requires a non-empty name; an exact-email hit on such a user used to fail the whole parse.
        // #5333: the neutral name, not the masked address, which AddPlayerDialog would copy into a seat.
        _userProfileRepositoryMock
            .Setup(r => r.GetByEmailAsync("senza.nome@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserProfileBuilder().WithEmail("senza.nome@example.com").WithDisplayName(null).Build());

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "senza.nome@example.com", MaxResults: 10), TestContext.Current.CancellationToken);

        result[0].DisplayName.Should().Be(PlayerDisplayNames.Player);
    }

    [Fact]
    public async Task Handle_WholeEmail_IsNotWrittenToTheLogs()
    {
        // For an email lookup the term is somebody's address.
        _userProfileRepositoryMock
            .Setup(r => r.GetByEmailAsync("carla@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserProfileBuilder().WithEmail("carla@example.com").Build());

        await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "carla@example.com", MaxResults: 10), TestContext.Current.CancellationToken);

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
            .Setup(r => r.SearchByDisplayNameAsync("mar", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { marta, luca });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "mar", MaxResults: 10), TestContext.Current.CancellationToken);

        var expected = shown
            ? new[] { (marta.Id.ToString(), name), (luca.Id.ToString(), "Marta e Luca") }
            : new[] { (luca.Id.ToString(), "Marta e Luca") };
        result.Select(r => (r.Id, r.DisplayName)).Should().Equal(expected);
        AnotherUsersName.ShouldShowOnlyAChosenName(result, name, shown);
    }

    [Theory]
    [MemberData(nameof(AnotherUsersName.Names), MemberType = typeof(AnotherUsersName))]
    [Trait("Issue", "5333")]
    public async Task Handle_WholeEmail_ReturnsTheUser_UnderTheNeutralNameWhenTheirsIsHidden(string name, bool shown)
    {
        _userProfileRepositoryMock
            .Setup(r => r.GetByEmailAsync(AnotherUsersName.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(name).Build());

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: AnotherUsersName.Email, MaxResults: 10), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.DisplayName.Should().Be(shown ? name : PlayerDisplayNames.Player);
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
            .Setup(r => r.SearchByDisplayNameAsync("mar", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden, visible });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "mar", MaxResults: 1), TestContext.Current.CancellationToken);

        result.Select(r => r.Id).Should().Equal(visible.Id.ToString());
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_NameSearch_StopsAskingWhenTheMatchesRunOut()
    {
        var hidden = new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(AnotherUsersName.LocalPart).Build();
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "mar", MaxResults: 2), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_NameSearch_KeepsAskingWhileTheHiddenMatchesFillThePage()
    {
        var firstHidden = new UserProfileBuilder().WithEmail(AnotherUsersName.Email).WithDisplayName(AnotherUsersName.LocalPart).Build();
        var secondHidden = new UserProfileBuilder().WithEmail("mario.neri@altrove.it").WithDisplayName("mario.neri").Build();
        var visible = new UserProfileBuilder().WithEmail("martina@altrove.it").WithDisplayName("Martina Neri").Build();
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("mar", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { firstHidden });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { firstHidden, secondHidden });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("mar", 4, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { firstHidden, secondHidden, visible });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "mar", MaxResults: 1), TestContext.Current.CancellationToken);

        result.Select(r => r.Id).Should().Equal(visible.Id.ToString());
        _userProfileRepositoryMock.Verify(
            r => r.SearchByDisplayNameAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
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
            .Setup(r => r.SearchByDisplayNameAsync("mar", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden, first });
        _userProfileRepositoryMock
            .Setup(r => r.SearchByDisplayNameAsync("mar", 4, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<UserProfile> { hidden, first, second, third });

        var result = await _handler.Handle(
            new SearchUsersQuery(SearchQuery: "mar", MaxResults: 2), TestContext.Current.CancellationToken);

        result.Select(r => r.Id).Should().Equal(first.Id.ToString(), second.Id.ToString());
    }
}
