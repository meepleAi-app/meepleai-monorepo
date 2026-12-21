using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Validators;
using Api.BoundedContexts.GameManagement.Domain.Entities.SessionAttachment;
using Api.Tests.Constants;
using FluentValidation.TestHelper;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Validators;

/// <summary>
/// #5485: uploading and deleting a photo carry the caller's user id, and the handlers decide on it. An empty caller is
/// refused here, before the handler; the handlers refuse it too. Each command below is valid in every other field.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5485")]
public sealed class SessionAttachmentCallerValidatorTests
{
    [Fact]
    public void Upload_WithAnEmptyCaller_IsInvalid()
    {
        var result = new UploadSessionAttachmentCommandValidator().TestValidate(Upload(Guid.Empty));

        result.ShouldHaveValidationErrorFor(x => x.RequestedBy);
    }

    [Fact]
    public void Upload_WithACaller_IsValid()
    {
        var result = new UploadSessionAttachmentCommandValidator().TestValidate(Upload(Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Delete_WithAnEmptyCaller_IsInvalid()
    {
        var result = new DeleteSessionAttachmentCommandValidator().TestValidate(
            new DeleteSessionAttachmentCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty));

        result.ShouldHaveValidationErrorFor(x => x.RequestedBy);
    }

    [Fact]
    public void Delete_WithACaller_IsValid()
    {
        var result = new DeleteSessionAttachmentCommandValidator().TestValidate(
            new DeleteSessionAttachmentCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    private static UploadSessionAttachmentCommand Upload(Guid requestedBy) =>
        new(
            SessionId: Guid.NewGuid(),
            PlayerId: Guid.NewGuid(),
            FileStream: Stream.Null,
            FileName: "plancia.png",
            ContentType: "image/png",
            FileSizeBytes: 2048,
            AttachmentType: AttachmentType.BoardState,
            Caption: null,
            SnapshotIndex: null,
            RequestedBy: requestedBy);
}
