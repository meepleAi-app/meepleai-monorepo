using Api.BoundedContexts.Administration.Domain.Events;
using Api.BoundedContexts.Administration.Domain.ValueObjects;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.Administration.Domain.Entities;

/// <summary>
/// A message sent from the public contact form (#5266). Until #5266 the form answered success and the
/// message went nowhere: not saved, not sent, not logged. Now it is saved, the admins see it in a
/// read-only list and get a notification, and it is deleted after <see cref="RetentionDays"/> days.
/// </summary>
internal sealed class ContactMessage : AggregateRoot<Guid>
{
    public const int NameMaxLength = 100;
    public const int EmailMaxLength = 255;
    public const int MessageMaxLength = 5000;

    /// <summary>How long a message is kept: the privacy notice says the same.</summary>
    public const int RetentionDays = 90;

    public string Name { get; private set; } = null!;
    public string Email { get; private set; } = null!;
    public string Subject { get; private set; } = null!;
    public string Message { get; private set; } = null!;
    public DateTime ReceivedAt { get; private set; }

    private ContactMessage(Guid id) : base(id) { }

    /// <summary>Rebuilds a stored message, without raising events.</summary>
    internal static ContactMessage Hydrate(
        Guid id, string name, string email, string subject, string message, DateTime receivedAt) =>
        new(id)
        {
            Name = name,
            Email = email,
            Subject = subject,
            Message = message,
            ReceivedAt = receivedAt,
        };

    /// <summary>A message the form has just received.</summary>
    public static ContactMessage Receive(string name, string email, string subject, string message, DateTime receivedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (!ContactSubject.IsKnown(subject))
        {
            throw new ArgumentException($"Unknown contact subject '{subject}'.", nameof(subject));
        }

        var contactMessage = new ContactMessage(Guid.NewGuid())
        {
            Name = name.Trim(),
            Email = email.Trim(),
            Subject = subject,
            Message = message.Trim(),
            ReceivedAt = receivedAt,
        };
        contactMessage.AddDomainEvent(new ContactMessageReceivedEvent(contactMessage.Id));
        return contactMessage;
    }
}
