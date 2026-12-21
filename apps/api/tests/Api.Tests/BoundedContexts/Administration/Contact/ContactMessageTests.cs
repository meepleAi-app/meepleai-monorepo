using Api.BoundedContexts.Administration.Application.Commands.Contact;
using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Events;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.Administration.Domain.ValueObjects;
using Api.BoundedContexts.Administration.Infrastructure.Scheduling;
using Api.Infrastructure.Entities.Administration;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Quartz;
using Xunit;

namespace Api.Tests.BoundedContexts.Administration.Contact;

/// <summary>
/// #5266: a message from the contact form is saved, its subject is a key of the form, a filled honeypot
/// saves nothing, and messages older than <see cref="ContactMessage.RetentionDays"/> days are deleted.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
public sealed class ContactMessageTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

    private static SendContactMessageCommand Command(string subject = ContactSubject.Support, string? website = null) =>
        new("Ada", "ada@example.com", subject, "Il PDF di Catan non si carica.", website);

    // ─── Domain ───

    [Fact]
    public void Receive_TrimsTheFields_AndRaisesTheEvent()
    {
        var message = ContactMessage.Receive("  Ada ", " ada@example.com ", ContactSubject.Feedback, "  Ciao  ", Now);

        message.Name.Should().Be("Ada");
        message.Email.Should().Be("ada@example.com");
        message.Message.Should().Be("Ciao");
        message.ReceivedAt.Should().Be(Now);
        message.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<ContactMessageReceivedEvent>()
            .Which.ContactMessageId.Should().Be(message.Id);
    }

    [Fact]
    public void Receive_RejectsASubjectThatIsNotAKeyOfTheForm()
    {
        var act = () => ContactMessage.Receive("Ada", "ada@example.com", "Rispondetemi subito", "Ciao", Now);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Hydrate_RaisesNoEvent()
    {
        ContactMessage.Hydrate(Guid.NewGuid(), "Ada", "ada@example.com", ContactSubject.Other, "Ciao", Now)
            .DomainEvents.Should().BeEmpty();
    }

    // ─── Validator ───

    [Theory]
    [InlineData(ContactSubject.General)]
    [InlineData(ContactSubject.Support)]
    [InlineData(ContactSubject.Feedback)]
    [InlineData(ContactSubject.Partnership)]
    [InlineData(ContactSubject.Press)]
    [InlineData(ContactSubject.Other)]
    public void Validator_AcceptsEveryKeyOfTheForm(string subject)
    {
        new SendContactMessageCommandValidator().Validate(Command(subject)).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Rispondetemi subito")]
    [InlineData("Support")]
    [InlineData("")]
    public void Validator_RejectsAFreeTextSubject(string subject)
    {
        // #5266: the subject used to be free text up to 200 characters.
        var result = new SendContactMessageCommandValidator().Validate(Command(subject));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(SendContactMessageCommand.Subject));
    }

    // ─── Handler ───

    [Fact]
    public async Task Handler_SavesTheMessage_AtTheTimeOfTheClock()
    {
        var repository = new Mock<IContactMessageRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();
        ContactMessage? saved = null;
        repository.Setup(r => r.AddAsync(It.IsAny<ContactMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ContactMessage, CancellationToken>((m, _) => saved = m);
        var handler = Handler(repository, unitOfWork);

        var id = await handler.Handle(Command(), TestContext.Current.CancellationToken);

        saved.Should().NotBeNull();
        saved!.Id.Should().Be(id);
        saved.Message.Should().Be("Il PDF di Catan non si carica.");
        saved.Email.Should().Be("ada@example.com");
        saved.ReceivedAt.Should().Be(Now);
        unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handler_WithTheHoneypotFilled_SavesNothing_AndStillAnswers()
    {
        var repository = new Mock<IContactMessageRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();
        var handler = Handler(repository, unitOfWork);

        var id = await handler.Handle(Command(website: "https://spam.example"), TestContext.Current.CancellationToken);

        id.Should().NotBe(Guid.Empty, "a bot gets the same answer as a person");
        repository.Verify(r => r.AddAsync(It.IsAny<ContactMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private static SendContactMessageCommandHandler Handler(
        Mock<IContactMessageRepository> repository, Mock<IUnitOfWork> unitOfWork) =>
        new(repository.Object, unitOfWork.Object, new FakeTimeProvider(new DateTimeOffset(Now)),
            NullLogger<SendContactMessageCommandHandler>.Instance);

    // ─── Retention ───

    [Fact]
    public async Task RetentionJob_DeletesTheMessagesOlderThanTheRetention_AndKeepsTheOthers()
    {
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        var old = Row(Now.AddDays(-ContactMessage.RetentionDays - 1));
        var justPast = Row(Now.AddDays(-ContactMessage.RetentionDays).AddSeconds(-1));
        var exactlyAtTheLimit = Row(Now.AddDays(-ContactMessage.RetentionDays));
        var recent = Row(Now.AddDays(-ContactMessage.RetentionDays + 1));
        var today = Row(Now);
        db.ContactMessages.AddRange(old, justPast, exactlyAtTheLimit, recent, today);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ChangeTracker.Clear();

        var job = new ContactMessageRetentionJob(
            db, new FakeTimeProvider(new DateTimeOffset(Now)), NullLogger<ContactMessageRetentionJob>.Instance);
        var context = new Mock<IJobExecutionContext>();
        context.SetupGet(c => c.CancellationToken).Returns(TestContext.Current.CancellationToken);

        await job.Execute(context.Object);

        db.ContactMessages.Select(m => m.Id).ToList()
            .Should().BeEquivalentTo(new[] { exactlyAtTheLimit.Id, recent.Id, today.Id }, "a message is kept for 90 days, not one second more");
    }

    [Fact]
    public void RetentionIs90Days_AsThePrivacyNoticeSays()
    {
        ContactMessage.RetentionDays.Should().Be(90);
    }

    private static ContactMessageEntity Row(DateTime receivedAt) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Ada",
        Email = "ada@example.com",
        Subject = ContactSubject.Support,
        Message = "Ciao",
        ReceivedAt = receivedAt,
    };
}
