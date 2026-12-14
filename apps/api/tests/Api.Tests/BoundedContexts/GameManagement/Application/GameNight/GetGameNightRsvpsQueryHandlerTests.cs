using Api.BoundedContexts.GameManagement.Application.Queries.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.Validation;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.GameNight;

/// <summary>
/// #2698: the RSVP roster read must be participant-scoped (organizer or invited), closing the
/// cross-tenant IDOR where any authenticated user could read another user's roster + names.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public class GetGameNightRsvpsQueryHandlerTests : IDisposable
{
    private readonly Mock<IGameNightEventRepository> _repo = new();
    private readonly MeepleAiDbContext _db;
    private readonly GetGameNightRsvpsQueryHandler _handler;

    public GetGameNightRsvpsQueryHandlerTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new MeepleAiDbContext(
            options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);
        _handler = new GetGameNightRsvpsQueryHandler(_repo.Object, _db);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private GameNightEvent PublishedEventWith(Guid organizerId, params Guid[] invitedUserIds)
    {
        var evt = GameNightEvent.Create(
            organizerId, "Serata privata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish(invitedUserIds.ToList());
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);
        return evt;
    }

    [Fact]
    public async Task Handle_NonParticipant_ThrowsForbidden()
    {
        // The core IDOR: a random authenticated user must NOT read another user's roster.
        var evt = PublishedEventWith(Guid.NewGuid(), Guid.NewGuid());

        var act = () => _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, Guid.NewGuid()), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Handle_Organizer_ReturnsRoster()
    {
        var organizerId = Guid.NewGuid();
        var evt = PublishedEventWith(organizerId, Guid.NewGuid());

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
    }

    /// <summary>
    /// #4780 — the roster of a night is read by every guest, and a user without a usable name appeared under
    /// their address (<c>DisplayName ?? Email</c>). Nor any other address: the old one, kept as a name after the
    /// address changed, is not the account's.
    /// </summary>
    [Theory]
    [Trait("Issue", "4780")]
    [InlineData(null, "Giocatore")]
    [InlineData("marta.rossi@example.com", "Giocatore")]
    [InlineData("Marta (marta.rossi@example.com)", "Giocatore")]
    [InlineData("marta@vecchio.it", "Giocatore")]
    [InlineData("Marta Rossi", "Marta Rossi")]
    public async Task Handle_TheRosterNeverShowsAGuestsAddress(string? profileName, string shown)
    {
        var organizerId = Guid.NewGuid();
        var invitedId = Guid.NewGuid();
        var evt = PublishedEventWith(organizerId, invitedId);
        _db.Users.Add(new Api.Infrastructure.Entities.UserEntity
        {
            Id = invitedId,
            Email = "marta.rossi@example.com",
            DisplayName = profileName,
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.UserName.Should().Be(shown);
    }

    [Fact]
    public async Task Handle_InvitedUser_ReturnsRoster()
    {
        var invitedUserId = Guid.NewGuid();
        var evt = PublishedEventWith(Guid.NewGuid(), invitedUserId);

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, invitedUserId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
    }

    // #5333: a draft invites any user id without telling them (PreInvite), a relation the organizer makes alone.

    private GameNightEvent DraftWith(Guid organizerId, Guid invitedUserId)
    {
        var evt = GameNightEvent.Create(
            organizerId, "Serata in bozza", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.PreInvite([invitedUserId]);
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);
        return evt;
    }

    private async Task SeedMartaAsync(Guid id, string name)
    {
        _db.Users.Add(new Api.Infrastructure.Entities.UserEntity
        {
            Id = id,
            Email = AnotherUsersName.Email,
            DisplayName = name,
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(AnotherUsersName.Names), MemberType = typeof(AnotherUsersName))]
    [Trait("Issue", "5333")]
    public async Task Handle_AnInviteeOfADraftWhoHasNotAnswered_IsNamedAsAStranger(string name, bool shown)
    {
        var organizerId = Guid.NewGuid();
        var martaId = Guid.NewGuid();
        var evt = DraftWith(organizerId, martaId);
        await SeedMartaAsync(martaId, name);

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.UserName.Should().Be(shown ? name : PlayerDisplayNames.Player);
        AnotherUsersName.ShouldShowOnlyAChosenName(result, name, shown);
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_AnInviteeOfADraftWhoAccepted_IsNamedAsAPlayer()
    {
        // The part before the «@» that they chose stays, as for every player of a night (#4780).
        var organizerId = Guid.NewGuid();
        var martaId = Guid.NewGuid();
        var evt = DraftWith(organizerId, martaId);
        evt.GetRsvp(martaId)!.Accept();
        await SeedMartaAsync(martaId, AnotherUsersName.LocalPart);

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.UserName.Should().Be(AnotherUsersName.LocalPart);
    }

    [Theory]
    [Trait("Issue", "5333")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_AnInviteeWhoHasNotAnswered_IsNamedAsAStranger_WhateverTheNight(bool aDraftCancelled)
    {
        // A published night told them, a draft cancelled never did: either way the invitation is the organizer's alone.
        var organizerId = Guid.NewGuid();
        var martaId = Guid.NewGuid();
        GameNightEvent evt;
        if (aDraftCancelled)
        {
            evt = DraftWith(organizerId, martaId);
            evt.Cancel();
        }
        else
        {
            evt = PublishedEventWith(organizerId, martaId);
        }

        await SeedMartaAsync(martaId, AnotherUsersName.LocalPart);

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.UserName.Should().Be(PlayerDisplayNames.Player);
    }

    [Theory]
    [Trait("Issue", "5333")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_AnInviteeWhoDidNotAccept_IsNamedAsAStranger(bool saidMaybe)
    {
        // Declining, or saying maybe, is no joining: the invitation is still the organizer's alone.
        var organizerId = Guid.NewGuid();
        var martaId = Guid.NewGuid();
        var evt = PublishedEventWith(organizerId, martaId);
        if (saidMaybe)
            evt.GetRsvp(martaId)!.SetMaybe();
        else
            evt.GetRsvp(martaId)!.Decline();
        await SeedMartaAsync(martaId, AnotherUsersName.LocalPart);

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.UserName.Should().Be(PlayerDisplayNames.Player);
    }

    [Fact]
    [Trait("Issue", "5333")]
    public async Task Handle_AnInviteeReadingTheRoster_SeesTheirOwnName()
    {
        // Their own name is no stranger's: the part of their own address before the «@» stays, answered or not.
        var organizerId = Guid.NewGuid();
        var martaId = Guid.NewGuid();
        var evt = DraftWith(organizerId, martaId);
        await SeedMartaAsync(martaId, AnotherUsersName.LocalPart);

        var result = await _handler.Handle(
            new GetGameNightRsvpsQuery(evt.Id, martaId), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.UserName.Should().Be(AnotherUsersName.LocalPart);
    }
}
