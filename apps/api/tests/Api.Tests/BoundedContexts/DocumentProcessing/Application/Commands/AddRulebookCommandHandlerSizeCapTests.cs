using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.DocumentProcessing.Domain.Services;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Exceptions;
using Api.SharedKernel.Services;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using TierLimits = Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects.TierLimits;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// #5397 (#5286: no purchase offers, anywhere): a rulebook over the plan's cap is told the cap, and offered no plan.
/// The same text as <see cref="UploadPdfCommandHandlerSizeLimitTests"/>, in the other handler that has it.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
public sealed class AddRulebookCommandHandlerSizeCapTests
{
    [Fact]
    [Trait("Issue", "5397")]
    public async Task ARulebookOverThePlansCap_IsRefusedWithoutAnOffer()
    {
        var userId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = "Catan",
            Description = "Test game",
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Status = 1,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        });
        db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SharedGameId = gameId,
            AddedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var dedup = new Mock<IPdfDeduplicationService>();
        dedup.Setup(d => d.ComputeContentHashAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("hash");
        dedup.Setup(d => d.EvaluateAsync("hash", gameId, null, userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PdfDedupResult(PdfDedupDecision.NewUpload, null, "hash"));
        var tier = new Mock<ITierEnforcementService>();
        tier.Setup(t => t.CanPerformAsync(userId, TierAction.UploadPdf, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        tier.Setup(t => t.GetLimitsAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TierLimits.FreeTier);
        var file = new Mock<IFormFile>();
        file.Setup(f => f.Length).Returns(TierLimits.FreeTier.MaxPdfSizeBytes + 1);
        file.Setup(f => f.FileName).Returns("rules.pdf");
        file.Setup(f => f.ContentType).Returns("application/pdf");
        file.Setup(f => f.OpenReadStream()).Returns(() => new MemoryStream(new byte[] { 0x25, 0x50, 0x44, 0x46 }));

        var handler = new AddRulebookCommandHandler(
            Mock.Of<IPdfDocumentRepository>(),
            db,
            Mock.Of<IMediator>(),
            Mock.Of<IBlobStorageService>(),
            tier.Object,
            Mock.Of<IBackgroundTaskService>(),
            Mock.Of<IPdfUploadQuotaService>(),
            dedup.Object,
            Mock.Of<ILogger<AddRulebookCommandHandler>>());

        var refused = await Assert.ThrowsAsync<TierLimitExceededException>(() => handler.Handle(
            new AddRulebookCommand(gameId, userId, file.Object), TestContext.Current.CancellationToken));

        // The whole text: any offer, however worded, changes it.
        refused.Message.Should().Be("The file is larger than your plan's limit (50 MB). Upload a file of up to 50 MB.");
    }
}
