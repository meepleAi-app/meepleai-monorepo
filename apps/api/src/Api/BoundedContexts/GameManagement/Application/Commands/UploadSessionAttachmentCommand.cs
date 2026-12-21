using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Domain.Entities.SessionAttachment;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Command to upload a session photo attachment.
/// Issue #5362 - UploadSessionAttachment CQRS command.
/// <para>
/// <c>PlayerId</c> is the seat the photo is for, as the client names it. <c>RequestedBy</c> (#5485) is the
/// authenticated caller: the handler lets them upload for that seat only if the seat is theirs, or if it is a guest
/// seat and they created the session.
/// </para>
/// </summary>
internal record UploadSessionAttachmentCommand(
    Guid SessionId,
    Guid PlayerId,
    Stream FileStream,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    AttachmentType AttachmentType,
    string? Caption,
    int? SnapshotIndex,
    Guid RequestedBy
) : ICommand<SessionAttachmentDto>;
