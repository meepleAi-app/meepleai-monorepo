namespace Api.Infrastructure.Entities.Administration;

/// <summary>
/// Row of <c>contact_messages</c>: a message from the public contact form (#5266).
/// </summary>
public sealed class ContactMessageEntity
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public DateTime ReceivedAt { get; set; }
}
