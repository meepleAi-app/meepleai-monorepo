using System.Net;
using System.Net.Http.Json;
using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// #5323: the invitation page (<c>GET /invitations/{token}</c>, and <c>POST /invitations/{token}/respond</c>, which
/// answers with the same DTO) is anonymous, the token being its only credential. The host's name on it never is, nor
/// holds, the organizer's address, nor is the part of it before the «@», which an accepted invitation stores as the
/// name: the page then says «A friend», as the invitation e-mails do.
/// </summary>
public sealed partial class GameNightInvitationEndpointsTests
{
    private const string HostFallback = "A friend";

    [Theory]
    [InlineData("marta.rossi@example.test", "marta.rossi@example.test", HostFallback)]
    [InlineData("luca.bianchi@example.test", "Luca (luca.bianchi@example.test)", HostFallback)]
    [InlineData("paolo.neri@example.test", "paolo.neri", HostFallback)]
    // The name an accepted invitation stores for an address with a «+»: cleaned of it.
    [InlineData("sara+club@example.test", "saraclub", HostFallback)]
    [InlineData("anna.verdi@example.test", "Anna", "Anna")]
    public async Task InvitationByToken_names_the_host_without_the_address_nor_its_part_before_the_at(
        string email, string displayName, string expected)
    {
        var organizerId = await SeedOrganizerAsync(email, displayName);
        var gameNightId = await SeedGameNightAsync(organizerId);
        var live = await SeedInvitationAsync(gameNightId, organizerId);
        var dead = await SeedInvitationAsync(gameNightId, organizerId, status: "Cancelled");
        var answered = await SeedInvitationAsync(gameNightId, organizerId);

        var responses = new[]
        {
            ("live link", await _client.GetAsync($"/api/v1/game-nights/invitations/{live.Token}")),
            ("dead link", await _client.GetAsync($"/api/v1/game-nights/invitations/{dead.Token}")),
            ("answer", await _client.PostAsJsonAsync(
                $"/api/v1/game-nights/invitations/{answered.Token}/respond", new { Response = "Accepted" })),
        };

        foreach (var (route, response) in responses)
        {
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"{route}: {body}");
            body.Should().NotContainEquivalentOf(email, $"{route}: an anonymous page never shows the host's address");
            var localPart = email[..email.IndexOf('@', StringComparison.Ordinal)];
            body.Should().NotContainEquivalentOf(localPart, $"{route}: nor the part of it before the @");
            if (expected == HostFallback)
                body.Should().NotContainEquivalentOf(displayName, $"{route}: nor a name made of it");

            var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
            dto!.HostDisplayName.Should().Be(expected, route);
        }
    }

    private async Task<Guid> SeedOrganizerAsync(string email, string displayName)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = displayName,
            Role = "user",
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }
}
