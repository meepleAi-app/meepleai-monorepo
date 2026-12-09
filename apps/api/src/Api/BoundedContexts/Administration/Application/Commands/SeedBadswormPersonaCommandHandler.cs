using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserLibrary;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.Administration.Application.Commands;

/// <summary>
/// Handler for SeedBadswormPersonaCommand.
///
/// Populates 10 library entries for badsworm@gmail.com (project owner, persona used
/// for the Nanolith libro-game dogfood demo): Nanolith, Catan, Root, Wingspan, Pandemic,
/// Ark Nova, 7 Wonders, Spirit Island, Terraforming Mars, Brass: Birmingham.
///
/// #5280: it no longer creates PdfDocument rows. It used to add mock placeholders under the
/// <see cref="PdfDocumentEntity.DemoMockFilePathPrefix"/> prefix, in Ready, Embedding and Pending,
/// with no file and no index, "so the UI can render every KB lifecycle state". The prefix kept them
/// out of the pipeline, so they stayed in that state for good, and they sat on shared games:
/// <c>DocumentReadiness</c> blocked the answers of 7 Wonders and Spirit Island for every user (a PDF
/// in progress), the drift audit marked the Ready ones' games "AI-ready", and the library counted them.
/// A game's KB state comes from its real PDFs; the lifecycle states are shown with frontend fixtures.
///
/// Every run first deletes the mock rows earlier runs left (<see cref="DeleteMockPdfsAsync"/>):
/// idempotent, and nothing to do where they never existed. It runs where this seed runs (Staging and
/// Dev profiles), before the skips below, because a library already seeded is exactly where they are.
///
/// Idempotency:
///   - skip if badsworm user not found
///   - skip if badsworm already has ≥10 library entries
///   - per-game: insert library entry only if missing (lookup by (UserId, SharedGameId))
/// </summary>
internal sealed class SeedBadswormPersonaCommandHandler : ICommandHandler<SeedBadswormPersonaCommand>
{
    private const string BadswormEmail = "badsworm@gmail.com";
    private const int OwnedStateInt = 3; // GameStateType.Owned
    private const int ExpectedLibrarySize = 10;

    private static readonly string[] LibraryTitles =
    {
        "Nanolith",
        "Catan",
        "Root",
        "Wingspan",
        "Pandemic",
        "Ark Nova",
        "7 Wonders",
        "Spirit Island",
        "Terraforming Mars",
        "Brass: Birmingham",
    };

    private readonly MeepleAiDbContext _db;
    private readonly ILogger<SeedBadswormPersonaCommandHandler> _logger;

    public SeedBadswormPersonaCommandHandler(
        MeepleAiDbContext db,
        ILogger<SeedBadswormPersonaCommandHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(SeedBadswormPersonaCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        await DeleteMockPdfsAsync(cancellationToken).ConfigureAwait(false);

        var badsworm = await _db.Users
            .FirstOrDefaultAsync(u => u.Email == BadswormEmail, cancellationToken)
            .ConfigureAwait(false);

        if (badsworm == null)
        {
            _logger.LogInformation(
                "Badsworm user not found — skipping persona seed (run SeedBadswormUser first)");
            return;
        }

        var existingCount = await _db.UserLibraryEntries
            .CountAsync(e => e.UserId == badsworm.Id, cancellationToken)
            .ConfigureAwait(false);

        if (existingCount >= ExpectedLibrarySize)
        {
            _logger.LogInformation(
                "Badsworm persona already has {Count} library entries — skipping",
                existingCount);
            return;
        }

        var libraryAdded = 0;
        var missingGames = new List<string>();

        foreach (var title in LibraryTitles)
        {
            var sharedGame = await _db.SharedGames
                .Where(g => !g.IsDeleted && g.Title == title)
                .Select(g => new { g.Id, g.Title })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (sharedGame == null)
            {
                missingGames.Add(title);
                continue;
            }

            var entryExists = await _db.UserLibraryEntries
                .AnyAsync(
                    e => e.UserId == badsworm.Id && e.SharedGameId == sharedGame.Id,
                    cancellationToken)
                .ConfigureAwait(false);

            if (!entryExists)
            {
                _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
                {
                    Id = Guid.NewGuid(),
                    UserId = badsworm.Id,
                    SharedGameId = sharedGame.Id,
                    AddedAt = DateTime.UtcNow,
                    CurrentState = OwnedStateInt,
                    StateChangedAt = DateTime.UtcNow,
                    OwnershipDeclaredAt = DateTime.UtcNow,
                });
                libraryAdded++;
            }
        }

        if (libraryAdded == 0)
        {
            _logger.LogInformation(
                "Badsworm persona seed: no changes (library entries={Count})",
                existingCount);
        }
        else
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation(
                "Badsworm persona seeded: +{Library} library entries",
                libraryAdded);
        }

        if (missingGames.Count > 0)
        {
            _logger.LogWarning(
                "Badsworm persona seed: {Count} games missing from catalog (run CatalogSeeder first): {Titles}",
                missingGames.Count,
                string.Join(", ", missingGames));
        }
    }

    /// <summary>
    /// #5280: deletes the mock PdfDocument rows earlier runs of this seed created — the
    /// <see cref="PdfDocumentEntity.DemoMockFilePathPrefix"/> prefix, no file. Only rows with no
    /// <c>vector_document</c> (a mock never had one: if a row has an index, it is not one of these)
    /// and that no shared-game document points to (that foreign key does not cascade).
    /// </summary>
    /// <remarks>
    /// A failure here is logged and does not stop the library seed: the two are independent, and the caller
    /// (<c>CatalogSeedLayer</c>) would only log it and skip the library too. The catalog flag
    /// <c>has_knowledge_base</c> that a deleted Ready mock may have raised is not reset here: the drift audit
    /// recomputes it from the source in both directions (#5280, second PR).
    /// </remarks>
    private async Task DeleteMockPdfsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var deleted = await _db.PdfDocuments
                .Where(p => p.FilePath.StartsWith(PdfDocumentEntity.DemoMockFilePathPrefix)
                    && !_db.VectorDocuments.Any(v => v.PdfDocumentId == p.Id)
                    && !_db.SharedGameDocuments.Any(d => d.PdfDocumentId == p.Id))
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            if (deleted > 0)
            {
                _logger.LogInformation(
                    "Badsworm persona seed: deleted {Count} mock pdf documents left by earlier runs (#5280)",
                    deleted);
            }
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "Badsworm persona seed: could not delete the mock pdf documents — seeding the library anyway");
        }
    }
}
