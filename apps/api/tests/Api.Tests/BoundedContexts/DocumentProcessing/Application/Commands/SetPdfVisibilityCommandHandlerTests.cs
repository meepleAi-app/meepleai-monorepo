using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// #5281, decision of 2026-12-09: on a catalog game a public PDF answers every user, so only an editor or above may
/// make one public. A user contributes a document through a share request, which an admin approves; they may still
/// make their own PDF private.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5281")]
public sealed class SetPdfVisibilityCommandHandlerTests
{
    private readonly Mock<IPdfDocumentRepository> _pdfs = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly PdfDocument _catalogPdf = new PdfDocumentBuilder().WithGameId(Guid.NewGuid()).Build();

    public SetPdfVisibilityCommandHandlerTests()
    {
        _pdfs.Setup(r => r.GetByIdAsync(_catalogPdf.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_catalogPdf);
    }

    private SetPdfVisibilityCommandHandler Handler() =>
        new(_pdfs.Object, _unitOfWork.Object, NullLogger<SetPdfVisibilityCommandHandler>.Instance);

    [Fact]
    public async Task AUser_MayNotMakeACatalogPdfPublic()
    {
        _catalogPdf.SharedGameId.Should().NotBeNull("the test needs a PDF on a catalog game");

        var act = () => Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "user"), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        _catalogPdf.IsPublic.Should().BeFalse();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("editor")]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task TheStaff_MayMakeACatalogPdfPublic(string role)
    {
        var result = await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, role), CancellationToken.None);

        result.Success.Should().BeTrue();
        _catalogPdf.IsPublic.Should().BeTrue();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AUser_MayMakeTheirCatalogPdfPrivate()
    {
        _catalogPdf.MakePublic();

        var result = await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, false, "user"), CancellationToken.None);

        result.Success.Should().BeTrue();
        _catalogPdf.IsPublic.Should().BeFalse();
    }
}
