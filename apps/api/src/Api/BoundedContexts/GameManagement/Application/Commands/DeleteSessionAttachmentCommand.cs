using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Command to soft-delete a session attachment.
/// Issue #5364 - Delete session attachment command.
/// <para>
/// <c>RequestedBy</c> (#5485) is the authenticated caller's user id. It replaces a seat id taken from the query
/// string: the handler trusted that id, and the open attachment list handed it to anyone.
/// </para>
/// </summary>
internal record DeleteSessionAttachmentCommand(
    Guid SessionId,
    Guid AttachmentId,
    Guid RequestedBy
) : ICommand;
