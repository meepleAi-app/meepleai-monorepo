using System.Net;
using System.Net.Http.Json;
using Api.Infrastructure;
using Api.Infrastructure.DomainEventOutbox;
using Api.Infrastructure.Entities.UserNotifications;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.Integration.Administration;

/// <summary>
/// The host of <see cref="ContactMessagesIntegrationTests"/>: the domain events are dispatched inline
/// (<see cref="DomainEventDispatchMode.Hybrid"/>), so the admins' notification is written during the request.
/// In <c>OutboxOnly</c> it would stay in the outbox and «no notification» would pass for nothing.
/// </summary>
public sealed class ContactMessagesHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "contact_messages")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IOptions<DomainEventOutboxOptions>>();
            services.AddSingleton<IOptions<DomainEventOutboxOptions>>(
                Options.Create(new DomainEventOutboxOptions { Mode = DomainEventDispatchMode.Hybrid }));
        }));
}

/// <summary>
/// #5266: the contact form delivers. Until #5266 <c>POST /contact</c> answered 200 and kept nothing; now the
/// message is in the admins' list, with its text and its sender, and every admin has a notification.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "5266")]
public sealed class ContactMessagesIntegrationTests : IClassFixture<ContactMessagesHostFixture>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ContactMessagesIntegrationTests(ContactMessagesHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ContactMessageItem(Guid Id, string Name, string Email, string Subject, string Message, DateTime ReceivedAt);

    private sealed record ContactMessagesPage(List<ContactMessageItem> Items, int TotalCount, int Page, int PageSize);

    [Fact]
    public async Task AMessageSentFromTheForm_IsInTheAdminList_WithItsTextAndSender_AndTheAdminIsNotified()
    {
        Guid adminId;
        string adminToken;
        using (var scope = _factory.Services.CreateScope())
        {
            (adminId, adminToken) = await TestSessionHelper.CreateAdminSessionAsync(
                scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), cancellationToken: Ct);
        }

        var text = $"Il PDF di Catan non si carica {Guid.NewGuid():N}";
        var post = await _factory.CreateClient().PostAsJsonAsync("/api/v1/contact", new
        {
            name = "Ada Lovelace",
            email = "ada@example.com",
            subject = "support",
            message = text,
            website = "",
        }, Ct);
        post.StatusCode.Should().Be(HttpStatusCode.OK);
        var id = await post.Content.ReadFromJsonAsync<Guid>(Ct);

        using var list = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, "/api/v1/admin/contact-messages?page=1&pageSize=100", adminToken);
        var response = await _factory.CreateClient().SendAsync(list, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await response.Content.ReadFromJsonAsync<ContactMessagesPage>(Ct);

        var item = page!.Items.Should().ContainSingle(m => m.Id == id).Which;
        item.Message.Should().Be(text);
        item.Name.Should().Be("Ada Lovelace");
        item.Email.Should().Be("ada@example.com");
        item.Subject.Should().Be("support");

        // The notification points to the list and carries nothing the sender wrote (#5266 review): its copies
        // outlive the 90 days of the message.
        var notification = (await NotificationsAsync(adminId)).Should().ContainSingle().Which;
        notification.Link.Should().Be("/admin/users/contact-messages");
        notification.Message.Should().NotContain(text).And.NotContain("ada@example.com").And.NotContain("Ada Lovelace");
    }

    [Fact]
    public async Task AFilledHoneypot_GetsTheSameAnswer_AndLeavesNothing()
    {
        var text = $"Compra ora {Guid.NewGuid():N}";
        var post = await _factory.CreateClient().PostAsJsonAsync("/api/v1/contact", new
        {
            name = "Bot",
            email = "bot@example.com",
            subject = "other",
            message = text,
            website = "https://spam.example",
        }, Ct);

        post.StatusCode.Should().Be(HttpStatusCode.OK);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.ContactMessages.AnyAsync(m => m.Message == text, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task TheListIsForAdminsOnly()
    {
        string userToken;
        using (var scope = _factory.Services.CreateScope())
        {
            (_, userToken) = await TestSessionHelper.CreateUserSessionAsync(
                scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), cancellationToken: Ct);
        }

        var anonymous = await _factory.CreateClient().GetAsync("/api/v1/admin/contact-messages", Ct);
        using var asUser = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, "/api/v1/admin/contact-messages", userToken);
        var user = await _factory.CreateClient().SendAsync(asUser, Ct);

        anonymous.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        user.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    private async Task<List<NotificationEntity>> NotificationsAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().Notifications.AsNoTracking()
            .Where(n => n.UserId == userId && n.Type == "admin_contact_message_received")
            .ToListAsync(Ct);
    }
}
