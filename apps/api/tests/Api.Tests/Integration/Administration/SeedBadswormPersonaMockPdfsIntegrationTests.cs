using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.Administration;

/// <summary>Host una volta per classe, database fresco per test (#4050): ogni test crea il suo utente badsworm.</summary>
public sealed class PersonaSeedHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "persona_seed");

/// <summary>
/// #5280 — il seed persona creava righe <c>PdfDocument</c> finte (prefisso <c>seed/</c>, nessun file, nessun indice) in
/// <c>Ready</c>, <c>Embedding</c> e <c>Pending</c>, «so the UI can render every KB lifecycle state». Il prefisso le
/// teneva fuori dalla pipeline, quindi restavano lì per sempre, su giochi condivisi: <c>DocumentReadiness</c> bloccava
/// le risposte di 7 Wonders e Spirit Island per tutti. Ora il seed non le crea, e cancella quelle dei giri precedenti.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "5280")]
public sealed class SeedBadswormPersonaMockPdfsIntegrationTests(PersonaSeedHostFixture fixture)
    : IClassFixture<PersonaSeedHostFixture>, IAsyncLifetime
{
    private const string BadswormEmail = "badsworm@gmail.com";

    private WebApplicationFactory<Program> Factory => fixture.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => fixture.BeginTestAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task TheSeed_FillsTheLibraryWithoutAnyPdf_SoEveryGameCanStillAnswer()
    {
        var userId = await SeedBadswormAsync();
        var sevenWonders = await SeedGameAsync("7 Wonders");
        var spiritIsland = await SeedGameAsync("Spirit Island");
        var catan = await SeedGameAsync("Catan");

        await RunSeedAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.UserLibraryEntries.Where(e => e.UserId == userId).Select(e => e.SharedGameId).ToListAsync(Ct))
            .Should().BeEquivalentTo([sevenWonders, spiritIsland, catan]);
        (await db.PdfDocuments.CountAsync(p => p.UploadedByUserId == userId, Ct)).Should().Be(0);

        var pdfs = scope.ServiceProvider.GetRequiredService<IPdfDocumentRepository>();
        foreach (var gameId in new[] { sevenWonders, spiritIsland, catan })
        {
            // #5281: asked as the persona, whose own PDFs count: a mock PDF left by the seed would block it.
            DocumentReadiness.Of(await pdfs.FindByGameIdAsync(gameId, Ct), PdfViewer.User(userId)).CanAnswer
                .Should().BeTrue("the persona seed must leave no PDF that blocks the answers of a shared game");
        }
    }

    [Fact]
    public async Task TheSeed_DeletesTheMockPdfsOfEarlierRuns_AndKeepsRealAndIndexedOnes()
    {
        var userId = await SeedBadswormAsync();
        var gameId = await SeedGameAsync("7 Wonders");
        var embeddingMock = await SeedPdfAsync(userId, gameId, $"{PdfDocumentEntity.DemoMockFilePathPrefix}badsworm/7-wonders/rulebook.pdf", "Embedding");
        var readyMock = await SeedPdfAsync(userId, gameId, $"{PdfDocumentEntity.DemoMockFilePathPrefix}badsworm/catan/rulebook.pdf", "Ready");
        var real = await SeedPdfAsync(userId, gameId, $"pdfs/{gameId}/{Guid.NewGuid():N}_rules.pdf", "Ready");
        // A seed/ row with an index is not a mock of this seed: left alone.
        var indexed = await SeedPdfAsync(userId, gameId, $"{PdfDocumentEntity.DemoMockFilePathPrefix}other/rulebook.pdf", "Ready");
        await SeedIndexAsync(indexed, gameId);

        await RunSeedAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var left = await db.PdfDocuments.Select(p => p.Id).ToListAsync(Ct);
        left.Should().NotContain([embeddingMock, readyMock]);
        left.Should().Contain([real, indexed]);
    }

    [Fact]
    public async Task TheCleanup_RunsEvenWhenTheLibraryIsAlreadySeeded()
    {
        // Where the mocks are: a persona seeded by an earlier run, whose library the seed skips.
        var userId = await SeedBadswormAsync();
        var gameId = await SeedGameAsync("7 Wonders");
        await RunSeedAsync();
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            for (var i = 0; i < 10; i++)
            {
                var extra = await TestSessionHelper.SeedSharedGameAsync(db, $"Gioco 5280 {i} {Guid.NewGuid():N}");
                db.UserLibraryEntries.Add(new Api.Infrastructure.Entities.UserLibrary.UserLibraryEntryEntity
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    SharedGameId = extra,
                    AddedAt = DateTime.UtcNow,
                    CurrentState = 3,
                    StateChangedAt = DateTime.UtcNow,
                });
            }
            await db.SaveChangesAsync(Ct);
        }
        var mock = await SeedPdfAsync(userId, gameId, $"{PdfDocumentEntity.DemoMockFilePathPrefix}badsworm/7-wonders/rulebook.pdf", "Pending");

        await RunSeedAsync();

        using var check = Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<MeepleAiDbContext>().PdfDocuments.AnyAsync(p => p.Id == mock, Ct))
            .Should().BeFalse();
    }

    [Fact]
    public async Task TheCleanup_LeavesAMockThatASharedGameDocumentPointsTo_AndStillSeedsTheLibrary()
    {
        // shared_game_documents → pdf_documents does not cascade: deleting such a row would fail the DELETE, and
        // without the guard the whole seed would stop before the library.
        var userId = await SeedBadswormAsync();
        var gameId = await SeedGameAsync("7 Wonders");
        var linked = await SeedPdfAsync(userId, gameId, $"{PdfDocumentEntity.DemoMockFilePathPrefix}badsworm/7-wonders/rulebook.pdf", "Ready");
        // Deleted in the same statement as the linked one would be: if the guard went, the DELETE would fail as a
        // whole and this one would stay too.
        var unlinked = await SeedPdfAsync(userId, gameId, $"{PdfDocumentEntity.DemoMockFilePathPrefix}badsworm/catan/rulebook.pdf", "Embedding");
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            db.SharedGameDocuments.Add(new Api.Infrastructure.Entities.SharedGameCatalog.SharedGameDocumentEntity
            {
                Id = Guid.NewGuid(),
                SharedGameId = gameId,
                PdfDocumentId = linked,
                DocumentType = 0,
                Version = "1.0",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = userId,
            });
            await db.SaveChangesAsync(Ct);
        }

        await RunSeedAsync();

        using var check = Factory.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await checkDb.PdfDocuments.AnyAsync(p => p.Id == linked, Ct)).Should().BeTrue();
        (await checkDb.PdfDocuments.AnyAsync(p => p.Id == unlinked, Ct)).Should().BeFalse();
        (await checkDb.UserLibraryEntries.AnyAsync(e => e.UserId == userId && e.SharedGameId == gameId, Ct)).Should().BeTrue();
    }

    [Fact]
    public async Task TheCleanup_RunsEvenWithoutTheBadswormUser()
    {
        // Where the persona was never created, the rows of an earlier seed still go.
        var someone = await SeedUserAsync();
        var gameId = await SeedGameAsync("Spirit Island");
        var mock = await SeedPdfAsync(someone, gameId, $"{PdfDocumentEntity.DemoMockFilePathPrefix}badsworm/spirit-island/rulebook.pdf", "Pending");

        await RunSeedAsync();

        using var check = Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<MeepleAiDbContext>().PdfDocuments.AnyAsync(p => p.Id == mock, Ct))
            .Should().BeFalse();
    }

    private async Task<Guid> SeedUserAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var (userId, _) = await TestSessionHelper.CreateUserSessionAsync(
            scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), cancellationToken: Ct);
        return userId;
    }

    private async Task RunSeedAsync()
    {
        using var scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new SeedBadswormPersonaCommand(), Ct);
    }

    private async Task<Guid> SeedBadswormAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var existing = await db.Users.Where(u => u.Email == BadswormEmail).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(Ct);
        if (existing is { } id)
            return id;

        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = BadswormEmail,
            DisplayName = "badsworm",
            Role = "user",
            Tier = "free",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    private async Task<Guid> SeedGameAsync(string title)
    {
        using var scope = Factory.Services.CreateScope();
        return await TestSessionHelper.SeedSharedGameAsync(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), title);
    }

    private async Task<Guid> SeedPdfAsync(Guid userId, Guid gameId, string filePath, string processingState)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var pdf = new PdfDocumentEntity
        {
            FileName = "rulebook.pdf",
            FilePath = filePath,
            FileSizeBytes = 250_000,
            UploadedByUserId = userId,
            UploadedAt = DateTime.UtcNow,
            SharedGameId = gameId,
            ProcessingState = processingState,
            ProcessedAt = processingState == "Ready" ? DateTime.UtcNow : null,
        };
        db.PdfDocuments.Add(pdf);
        await db.SaveChangesAsync(Ct);
        return pdf.Id;
    }

    private async Task SeedIndexAsync(Guid pdfId, Guid gameId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            PdfDocumentId = pdfId,
            GameId = gameId,
            SharedGameId = gameId,
            ChunkCount = 3,
            TotalCharacters = 300,
            IndexingStatus = "completed",
            IndexedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
    }
}
