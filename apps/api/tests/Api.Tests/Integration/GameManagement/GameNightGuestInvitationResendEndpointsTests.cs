using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// #4706 — <c>POST /api/v1/game-nights/{id}/guest-invitations/{invitationId}/resend</c>: the organizer sends a pending
/// invitation by email again, with the same link, at most once an hour.
/// </summary>
/// <remarks>
/// The email double belongs to the class fixture and keeps the calls of every test of the class, so each test counts
/// only the calls to its own address, made unique by the test.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "4706")]
public sealed class GameNightGuestInvitationResendEndpointsTests
    : IClassFixture<GameNightInvitationHostFixture>, IAsyncLifetime
{
    private readonly GameNightInvitationHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public GameNightGuestInvitationResendEndpointsTests(GameNightInvitationHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        _client = _hostFixture.Client;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Resend_APendingInvitation_SendsTheSameLinkAgain_ThenWaitsAnHour()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(nightId, organizerId, createdAt: DateTimeOffset.UtcNow.AddHours(-2));

        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        EmailsTo(invitation.Email).Should().Be(1, "the guest gets the invitation once more");
        AcceptLinksTo(invitation.Email).Should().ContainSingle()
            .Which.Should().Contain(invitation.Token, "it is the same invitation, so a link already held keeps working");

        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be((HttpStatusCode)429,
            "an address that did not ask for these emails is written to at most once an hour");
        EmailsTo(invitation.Email).Should().Be(1, "a refused resend sends nothing");

        (await ReloadAsync(invitation.Id)).LastResentAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Resend_WithinAnHourOfTheCreation_IsRefused()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(nightId, organizerId, createdAt: DateTimeOffset.UtcNow.AddMinutes(-10));

        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be((HttpStatusCode)429,
            "the creation sent the email ten minutes ago");
        EmailsTo(invitation.Email).Should().Be(0);
    }

    [Fact]
    public async Task Resend_AnExpiredPendingInvitation_RenewsTheExpiry_AndTheLinkCanBeAnswered()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            nightId, organizerId,
            createdAt: DateTimeOffset.UtcNow.AddDays(-15),
            expiresAt: DateTimeOffset.UtcNow.AddDays(-1));

        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ReloadAsync(invitation.Id)).ExpiresAt.Should().BeAfter(DateTimeOffset.UtcNow.AddDays(13),
            "the host renews it by the configured fourteen days");

        var answer = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond", new { Response = "Accepted" });
        answer.StatusCode.Should().Be(HttpStatusCode.OK, "without the renewal the link sent again would answer 410");
    }

    [Fact]
    public async Task Resend_AnAnsweredInvitation_IsAConflict()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            nightId, organizerId, createdAt: DateTimeOffset.UtcNow.AddHours(-2), status: "Accepted");

        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        EmailsTo(invitation.Email).Should().Be(0);
    }

    [Fact]
    public async Task Resend_ForANightThatHasBegun_IsAConflict()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId, scheduledAt: DateTimeOffset.UtcNow.AddHours(-1));
        var invitation = await SeedInvitationAsync(nightId, organizerId, createdAt: DateTimeOffset.UtcNow.AddHours(-2));

        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        EmailsTo(invitation.Email).Should().Be(0);
    }

    [Fact]
    public async Task Resend_ByAnotherUser_IsForbidden_AndAnInvitationOfAnotherNight_IsNotFound()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(nightId, organizerId, createdAt: DateTimeOffset.UtcNow.AddHours(-2));
        var (_, strangerSession) = await OrganizerAsync();

        (await ResendAsync(nightId, invitation.Id, strangerSession)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var otherNightId = await SeedNightAsync(organizerId);
        (await ResendAsync(otherNightId, invitation.Id, session)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        EmailsTo(invitation.Email).Should().Be(0);
    }

    [Fact]
    public async Task Resend_ToAnAddressThatOptedOut_AnswersAsForAnyone_AndSendsNothing()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(nightId, organizerId, createdAt: DateTimeOffset.UtcNow.AddHours(-2));
        await SeedOptOutAsync(invitation);

        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be(HttpStatusCode.NoContent,
            "the organizer must not learn who opted out");
        (await ResendAsync(nightId, invitation.Id, session)).StatusCode.Should().Be((HttpStatusCode)429,
            "the interval runs as for anyone, or its absence would tell");
        EmailsTo(invitation.Email).Should().Be(0, "an address that asked to stop is not written to");
    }

    [Fact]
    public async Task Resend_WhenTheEmailFails_GivesTheClaimBack()
    {
        var (organizerId, session) = await OrganizerAsync();
        var nightId = await SeedNightAsync(organizerId);
        var expiresAt = DateTimeOffset.UtcNow.AddDays(-1);
        var invitation = await SeedInvitationAsync(
            nightId, organizerId, createdAt: DateTimeOffset.UtcNow.AddDays(-15), expiresAt: expiresAt);
        var address = invitation.Email;
        _hostFixture.EmailService
            .Setup(s => s.SendGameNightInvitationEmailAsync(
                It.Is<string>(to => string.Equals(to, address, StringComparison.Ordinal)), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<string?>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<GameNightEmailLocale>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("smtp down"));

        var response = await ResendAsync(nightId, invitation.Id, session);

        response.IsSuccessStatusCode.Should().BeFalse();
        var after = await ReloadAsync(invitation.Id);
        after.LastResentAt.Should().BeNull("no email left, so the organizer may try again at once");
        after.ExpiresAt.Should().BeCloseTo(expiresAt, TimeSpan.FromMilliseconds(1), "the renewal goes back with the claim");
    }

    // ────────────────────────────────────────────────────────────────────
    // Helpers
    // ────────────────────────────────────────────────────────────────────

    private Task<HttpResponseMessage> ResendAsync(Guid nightId, Guid invitationId, string session) =>
        _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, $"/api/v1/game-nights/{nightId}/guest-invitations/{invitationId}/resend", session));

    private int EmailsTo(string address) =>
        _hostFixture.EmailService.Invocations.Count(i =>
            i.Method.Name == nameof(IGameNightEmailService.SendGameNightInvitationEmailAsync)
            && string.Equals((string)i.Arguments[0], address, StringComparison.Ordinal));

    private List<string> AcceptLinksTo(string address) =>
        _hostFixture.EmailService.Invocations
            .Where(i => i.Method.Name == nameof(IGameNightEmailService.SendGameNightInvitationEmailAsync)
                && string.Equals((string)i.Arguments[0], address, StringComparison.Ordinal))
            .Select(i => (string)i.Arguments[6])
            .ToList();

    private async Task<(Guid UserId, string Session)> OrganizerAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.CreateUserSessionAsync(db);
    }

    private async Task<Guid> SeedNightAsync(Guid organizerId, DateTimeOffset? scheduledAt = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var id = Guid.NewGuid();
        db.GameNightEvents.Add(new GameNightEventEntity
        {
            Id = id,
            OrganizerId = organizerId,
            Title = "Serata",
            ScheduledAt = scheduledAt ?? DateTimeOffset.UtcNow.AddDays(7),
            Location = "Casa",
            MaxPlayers = 6,
            GameIdsJson = "[]",
            Status = "Published",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<GameNightInvitationEntity> SeedInvitationAsync(
        Guid nightId,
        Guid organizerId,
        DateTimeOffset createdAt,
        DateTimeOffset? expiresAt = null,
        string status = "Pending")
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var entity = new GameNightInvitationEntity
        {
            Id = Guid.NewGuid(),
            Token = Token(),
            UnsubscribeKey = Token(),
            GameNightId = nightId,
            Email = $"guest-{Guid.NewGuid():N}@example.com",
            Status = status,
            ExpiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddDays(14),
            RespondedAt = string.Equals(status, "Pending", StringComparison.Ordinal) ? null : DateTimeOffset.UtcNow,
            CreatedAt = createdAt,
            CreatedBy = organizerId,
        };
        db.GameNightInvitations.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private async Task SeedOptOutAsync(GameNightInvitationEntity invitation)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.GameNightGuestEmailOptOuts.Add(new GameNightGuestEmailOptOutEntity
        {
            Id = Guid.NewGuid(),
            Email = invitation.Email,
            OptedOutAt = DateTimeOffset.UtcNow,
            SourceInvitationId = invitation.Id,
        });
        await db.SaveChangesAsync();
    }

    private async Task<GameNightInvitationEntity> ReloadAsync(Guid invitationId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.GameNightInvitations.AsNoTracking().SingleAsync(i => i.Id == invitationId);
    }

    private static string Token()
    {
        // 22-char base62, the shape of InvitationToken.Generate(). Crypto RNG (CA5394).
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var chars = new char[22];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }
}
