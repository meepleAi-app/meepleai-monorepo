using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.Administration.Application.Commands.Contact;

/// <summary>
/// Command to submit a contact form message.
/// Public endpoint — no authentication required.
/// </summary>
/// <param name="Name">The sender's name.</param>
/// <param name="Email">The sender's address, where an admin can reply.</param>
/// <param name="Subject">A key of the form's drop-down (<c>ContactSubject</c>), never free text.</param>
/// <param name="Website">
/// #5266: honeypot. The form hides this field from people, so a person leaves it empty; a bot that fills
/// every field does not. When it is filled, a request that passes validation still gets a success, and
/// nothing is saved (an invalid one gets the validation error, before the honeypot is looked at).
/// </param>
/// <param name="Message">The text of the message.</param>
internal record SendContactMessageCommand(
    string Name,
    string Email,
    string Subject,
    string Message,
    string? Website = null
) : ICommand<Guid>;
