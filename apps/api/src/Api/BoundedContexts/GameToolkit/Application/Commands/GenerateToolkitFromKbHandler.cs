using System.Text.Json;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.GameToolkit.Application.DTOs;
using Api.BoundedContexts.GameToolkit.Application.Validators;
using Api.BoundedContexts.GameToolkit.Domain.Entities;
using Api.BoundedContexts.GameToolkit.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Observability;
using Api.Services;
using Api.SharedKernel.Application;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.GameToolkit.Application.Commands;

/// <summary>
/// Generates an AI-powered toolkit suggestion by querying KB vector chunks
/// for game rules and asking the LLM to extract mechanical components.
/// Returns the suggestion DTO (not persisted — caller reviews and applies).
/// </summary>
internal class GenerateToolkitFromKbHandler
    : IRequestHandler<GenerateToolkitFromKbCommand, AiToolkitSuggestionDto>
{
    private const float ConfidenceThreshold = 0.6f;
    private const int MinChunksForFullConfidence = 5;
    private const int MaxChunksPerQuery = 5;
    private const int MaxTotalChunks = 15;

    private static readonly string[] ExtractionQueries =
    [
        "dice requirements types quantity faces rolling",
        "counters resources tokens points tracking per player",
        "timer time limit turn duration countdown",
        "scoring points victory conditions ranking dimensions",
        "turn order round phases sequence players"
    ];

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly IHybridSearchService _hybridSearchService;
    private readonly ILlmService _llmService;
    private readonly IRagAccessService _ragAccessService;
    private readonly IGameCoreDataProvider _gameCoreData;
    private readonly IValidator<AiToolkitSuggestionDto> _suggestionValidator;
    private readonly ILogger<GenerateToolkitFromKbHandler> _logger;
    private readonly IAiToolkitSuggestionCacheRepository? _cacheRepository;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly IPdfDocumentRepository? _pdfDocuments;

    public GenerateToolkitFromKbHandler(
        IHybridSearchService hybridSearchService,
        ILlmService llmService,
        IRagAccessService ragAccessService,
        IGameCoreDataProvider gameCoreData,
        ILogger<GenerateToolkitFromKbHandler> logger,
        IValidator<AiToolkitSuggestionDto>? suggestionValidator = null,
        IAiToolkitSuggestionCacheRepository? cacheRepository = null,
        IUnitOfWork? unitOfWork = null,
        IPdfDocumentRepository? pdfDocuments = null)
    {
        _hybridSearchService = hybridSearchService ?? throw new ArgumentNullException(nameof(hybridSearchService));
        _llmService = llmService ?? throw new ArgumentNullException(nameof(llmService));
        _ragAccessService = ragAccessService ?? throw new ArgumentNullException(nameof(ragAccessService));
        _gameCoreData = gameCoreData ?? throw new ArgumentNullException(nameof(gameCoreData));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // Validator is optional with default fallback to allow legacy DI registrations
        // (existing tests didn't pass a validator). Use AiToolkitSuggestionValidator as default.
        _suggestionValidator = suggestionValidator ?? new AiToolkitSuggestionValidator();
        _cacheRepository = cacheRepository; // null = cache disabled (legacy/test mode)
        _unitOfWork = unitOfWork;
        _pdfDocuments = pdfDocuments; // null = cannot tell whose the PDFs are: no cache
    }

    public async Task<AiToolkitSuggestionDto> Handle(
        GenerateToolkitFromKbCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // #5281 (ADR-101): the cache is per game, the search reads the public PDFs and the requester's. A requester with
        // PDFs of their own on the game that are not public would write a suggestion built on them for everyone, and
        // read one built without them: for them there is no cache, either way.
        var useCache = _cacheRepository is not null
            && !await MayOwnNonPublicPdfsAsync(command, cancellationToken).ConfigureAwait(false);

        // ADR-069 (#2383): Cache-aside read. Errors are swallowed — cache infra must not
        // degrade LLM generation UX.
        if (useCache)
        {
            try
            {
                var cached = await _cacheRepository!.GetByGameIdAsync(command.GameId, cancellationToken)
                    .ConfigureAwait(false);
                if (cached is not null)
                {
                    _logger.LogInformation("AiToolkit cache HIT for game {GameId}", command.GameId);
                    MeepleAiMetrics.RecordAiToolkitCacheHit();
                    return JsonSerializer.Deserialize<AiToolkitSuggestionDto>(cached.SuggestionJson, CacheJsonOptions)!;
                }
                MeepleAiMetrics.RecordAiToolkitCacheMiss();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "AiToolkit cache GET failed for game {GameId}; falling back to LLM",
                    command.GameId);
                MeepleAiMetrics.RecordAiToolkitCacheMiss();
            }
        }

        // 1. Validate game exists
        var coreData = await _gameCoreData
            .GetCoreDataAsync(GameRef.Shared(command.GameId), cancellationToken)
            .ConfigureAwait(false);

        if (coreData is null)
            throw new NotFoundException("Game", command.GameId.ToString());

        // 2. Resolve accessible KB card IDs for this user/game.
        //
        // #4243: sono id di `vector_documents`, e servono solo a sapere se c'è qualcosa da leggere.
        // NON vanno passati alla ricerca come filtro per documento: quello è una lista di id di
        // PDF. Finivano lì, in quinta posizione, e il braccio lessicale li confrontava con
        // `PdfDocumentId` senza trovare nulla: il toolkit nasceva dal solo braccio vettoriale.
        // La ricerca è già limitata al gioco, e le schede accessibili sono i documenti di quel gioco
        // con un indice cercabile che il richiedente può leggere (#5288: `UserRole.Admin` apre solo
        // il controllo d'accesso, non i PDF), cioè quelli che legge la ricerca con
        // `PdfViewer.User(command.UserId)`: nessun filtro in più dà lo stesso insieme, quello del braccio
        // lessicale. Il braccio vettoriale legge un PDF legacy che nomina due giochi sotto quello scelto da
        // chi l'ha scritto, quindi sul gioco del catalogo può leggerne meno (revisione di #5288).
        var accessibleCardIds = await _ragAccessService
            .GetAccessibleKbCardsAsync(command.UserId, command.GameId, UserRole.Admin, cancellationToken)
            .ConfigureAwait(false);

        if (accessibleCardIds.Count == 0)
            throw new ConflictException(
                $"No documents found in knowledge base for game {command.GameId}. Upload and index PDF rulebooks first.");

        // 3. 🔴 Una ricerca ibrida per categoria di estrazione, IN SEQUENZA — non `Task.WhenAll`.
        //
        // `IHybridSearchService` è `AddScoped` (`Extensions/ApplicationServiceExtensions.cs:87`) e
        // iniettato qui una volta sola, quindi le cinque ricerche giravano sulla STESSA istanza, e
        // i suoi due bracci raggiungono entrambi il `MeepleAiDbContext` scoped della richiesta:
        // il lessicale via `SqlQueryRaw` in `KeywordSearchService` (che inietta il contesto),
        // il vettoriale via `GetDbConnection()` in `PgVectorStoreAdapter` (idem). Un DbContext non
        // è thread-safe — il meccanismo è quello di #4059.
        //
        // La prova sta nel codice, non nell'ipotesi: `HybridSearchService.SearchHybridAsync` porta
        // il commento di #3786, che ha reso SEQUENZIALI quei due bracci per questa identica causa,
        // misurata su staging (267 `InvalidOperationException`, 428 ricerche per-gioco senza
        // braccio vettoriale su 1759). Questo handler reintroduceva la sovrapposizione un livello
        // SOPRA, con 5 ricerche invece di 2, vanificando quella correzione.
        //
        // E la collisione era quasi certa, non probabilistica: `SearchHybridAsync` apre con due
        // round-trip al DB (`ResolveFtsConfigAsync`, `ResolveGameTitleAsync`) PRIMA di qualunque
        // HTTP, quindi i cinque task arrivavano al contesto a microsecondi l'uno dall'altro, prima
        // che l'embedding della query (~1,4 s) potesse sfasarli.
        //
        // I due sintomi dipendevano da quale braccio perdeva la corsa:
        //   - vettoriale: l'eccezione è catturata dentro `HybridSearchService` («Vector search
        //     failed, falling back to keyword-only»), quindi 200 con meno dati del dovuto —
        //     suggerimento costruito su meno chunk e peggiori, `ConfidenceScore`/`ChunksAnalyzed`/
        //     `KbCoveragePercent` più bassi e `RequiresHumanReview` che scattava per una causa che
        //     non ha nulla a che vedere col contenuto della KB. È la forma di #3843.
        //   - lessicale: `KeywordSearchService` rilancia, `HybridSearchService` fa `LogAndRethrow`,
        //     qui nessuno cattura → 500 su `POST /api/v1/game-toolkits/{id}/generate-from-kb`.
        //
        // Terzo effetto, chiuso dalla stessa correzione: `SetCommandTimeout(5)` e il suo ripristino
        // in `KeywordSearchService` sono stato mutabile di quel singolo contesto, e con cinque
        // bracci concorrenti un task che ripristinava il timeout toglieva il cap a un altro.
        //
        // Il parallelismo non comprava niente: le query vanno su una connessione sola, che il pool
        // serializza comunque. Nel progetto non è registrato alcun `IDbContextFactory`, quindi un
        // contesto per ricerca non è nemmeno un'opzione disponibile.
        var allResults = new List<HybridSearchResult>(ExtractionQueries.Length * MaxChunksPerQuery);
        foreach (var extractionQuery in ExtractionQueries)
        {
            var queryResults = await _hybridSearchService
                .SearchAsync(
                    // #5281: the toolkit is the requester's: the public PDFs and theirs.
                    extractionQuery, command.GameId, PdfViewer.User(command.UserId), SearchMode.Hybrid, MaxChunksPerQuery,
                    pdfDocumentIds: null, vectorWeight: 0.7f, keywordWeight: 0.3f,
                    keywordMinScore: 0.01,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            allResults.AddRange(queryResults);
        }

        // 4. Deduplicate by ChunkId, keep top N by score
        var uniqueChunks = allResults
            .GroupBy(r => r.ChunkId, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(r => r.HybridScore).First())
            .OrderByDescending(r => r.HybridScore)
            .Take(MaxTotalChunks)
            .ToList();

        _logger.LogInformation(
            "GenerateToolkitFromKb: retrieved {ChunkCount} unique chunks for game {GameId}",
            uniqueChunks.Count, command.GameId);

        // 5. Build prompts
        var gameTitle = coreData.Title;
        var userPrompt = BuildUserPrompt(gameTitle, uniqueChunks);

        // 6. Call LLM (primary attempt)
        var suggestion = await _llmService
            .GenerateJsonAsync<AiToolkitSuggestionDto>(
                ToolkitExtractionPrompts.SystemPrompt, userPrompt,
                RequestSource.RagPipeline, cancellationToken)
            .ConfigureAwait(false);

        // 7. Retry with simplified prompt if primary returned null
        if (suggestion is null)
        {
            _logger.LogWarning(
                "Primary LLM call returned null for game {GameId}, retrying with simplified prompt",
                command.GameId);

            suggestion = await _llmService
                .GenerateJsonAsync<AiToolkitSuggestionDto>(
                    ToolkitExtractionPrompts.RetrySystemPrompt, userPrompt,
                    RequestSource.RagPipeline, cancellationToken)
                .ConfigureAwait(false);
        }

        if (suggestion is null)
            throw new InvalidOperationException(
                $"LLM failed to generate a valid toolkit suggestion for game {command.GameId} after retry.");

        // 7b. Validate LLM output against schema invariants (issue #1747 B19-3c).
        // We do NOT throw on validation failure — we log, force human review, and return the
        // suggestion anyway so an admin can correct it via ApplyAiToolkitSuggestionCommand.
        var validation = await _suggestionValidator
            .ValidateAsync(suggestion, cancellationToken)
            .ConfigureAwait(false);

        var validationFailed = !validation.IsValid;
        if (validationFailed)
        {
            var errors = string.Join(" | ",
                validation.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"));
            _logger.LogWarning(
                "AI toolkit suggestion failed schema validation for game {GameId}. Errors: {ValidationErrors}. Forcing RequiresHumanReview=true.",
                command.GameId, errors);
        }

        // 8. Compute confidence metrics
        var avgScore = uniqueChunks.Count > 0
            ? uniqueChunks.Average(c => c.HybridScore)
            : 0f;
        var coverageFactor = Math.Min(1f, (float)uniqueChunks.Count / MinChunksForFullConfidence);
        var confidenceScore = avgScore * coverageFactor;
        // Force review if either confidence is low OR schema validation failed.
        var requiresHumanReview = confidenceScore < ConfidenceThreshold || validationFailed;

        _logger.LogInformation(
            "GenerateToolkitFromKb: game={GameId} chunks={Chunks} avgScore={AvgScore:F2} confidence={Confidence:F2} validationOk={ValidationOk} requiresReview={RequiresReview}",
            command.GameId, uniqueChunks.Count, avgScore, confidenceScore, !validationFailed, requiresHumanReview);

        var result = suggestion with
        {
            ConfidenceScore = confidenceScore,
            ChunksAnalyzed = uniqueChunks.Count,
            KbCoveragePercent = coverageFactor * 100f,
            RequiresHumanReview = requiresHumanReview
        };

        // ADR-069 (#2383): Cache write-back. Errors are swallowed — the caller
        // must receive the generated result even when the cache layer is unavailable.
        //
        // PR #2409 open question #2 resolution (transaction safety, brainstorm 2026-06-16):
        // The SaveChangesAsync call below commits the cache entry. This handler is a pure
        // read+generate flow: it does not stage any other writes to the UoW prior to this
        // point, so the SaveChangesAsync commits ONLY the cache entry — no risk of
        // committing partial outer-transaction state.
        //
        // INVARIANT: do NOT add any AddAsync / UpdateAsync calls earlier in this Handle
        // method without also moving the cache write-back into a separate transaction
        // (or refactoring to a domain-event-driven write-back). Adding new writes earlier
        // would cause the SaveChangesAsync here to commit them too, breaking the
        // "cache failure doesn't affect business state" guarantee.
        if (useCache)
        {
            try
            {
                var entry = AiToolkitSuggestionCacheEntry.Create(
                    command.GameId,
                    JsonSerializer.Serialize(result, CacheJsonOptions),
                    kbVersion: null); // KbVersion tracking deferred per ADR-069 spec §"Out of scope"
                await _cacheRepository!.UpsertAsync(entry, cancellationToken).ConfigureAwait(false);
                if (_unitOfWork is not null)
                    await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "AiToolkit cache UPSERT failed for game {GameId}; result returned without caching",
                    command.GameId);
            }
        }

        return result;
    }

    /// <summary>
    /// Whether the requester may have PDFs of their own on the game that are not public. When that cannot be told — no
    /// repository, or the check failed — the answer is yes: a missed cache costs a generation, a shared one leaks a PDF.
    /// </summary>
    private async Task<bool> MayOwnNonPublicPdfsAsync(GenerateToolkitFromKbCommand command, CancellationToken cancellationToken)
    {
        if (_pdfDocuments is null)
            return true;

        try
        {
            return await _pdfDocuments
                .HasOwnNonPublicPdfsAsync(command.GameId, command.UserId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Could not tell whether the requester has non-public PDFs on game {GameId}; generating without the cache",
                command.GameId);
            return true;
        }
    }

    private static string BuildUserPrompt(string gameTitle, IReadOnlyList<HybridSearchResult> chunks)
    {
        var contextParts = chunks.Select((c, i) =>
            $"[{i + 1}] (score={c.HybridScore:F2})\n{c.Content}");

        return
            $"Game: {gameTitle}\n\n" +
            $"Rulebook excerpts:\n{string.Join("\n\n---\n\n", contextParts)}\n\n" +
            $"Extract the toolkit configuration for \"{gameTitle}\" from the excerpts above.";
    }
}
