using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Models;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.MechanicClaimInjection;
using Api.BoundedContexts.KnowledgeBase.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Reranking;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Helpers;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.Models;
using Api.Observability;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #4168 (ADR-095 D3): la pipeline di risposta unica. Legge la versione pubblicata del profilo una
/// volta per richiesta e da lì prende tutto ciò che decide la risposta: lingua del prompt, recupero,
/// reranking, prompt, modello e parametri di generazione.
/// </summary>
/// <remarks>
/// I passi, nell'ordine di D3:
/// <list type="number">
/// <item>accesso (possesso dichiarato, KB pubblica, gioco privato): <see cref="IAnswerPreconditions"/>;</item>
/// <item>quota del piano, prima della cache: anche una risposta servita dalla cache è una domanda
/// (<see cref="IAnswerPreconditions"/>, consegna 5g-b). Si conta a risposta consegnata. Non la
/// leggono né la contano la prova di una bozza (#4169) e la continuazione di una risposta tagliata
/// (#4389);</item>
/// <item>recupero nella lingua di chi chiede;</item>
/// <item>reranking, se il profilo lo vuole;</item>
/// <item>prompt dalla versione pubblicata;</item>
/// <item>generazione tramite il gateway, con riserva e circuit breaker;</item>
/// <item>copyright: tier per citazione;</item>
/// <item>registro: metriche, cache, costo con la versione del profilo.</item>
/// </list>
/// #5367: a risposta completa, prima del Complete, la domanda e la risposta si salvano nel thread della chat del gioco
/// nominato dalla richiesta (<see cref="IChatAnswerRecorder"/>), con i riferimenti al manuale, che il Complete porta in
/// ogni caso.
/// La usa <c>StreamQa</c>. <c>AskQuestion</c> e la ricerca fra giochi (<see cref="CrossGameAnswerFlow"/>)
/// hanno ancora il loro percorso, ma eseguono i passi 1 e 2 nello stesso punto,
/// <see cref="IAnswerPreconditions"/> (consegne 5g-a e 5g-b). Il contratto
/// SSE è quello che <c>StreamQaSseContractCharacterizationTests</c> fissava prima dello spostamento.
/// </remarks>
internal sealed class AnswerPipeline : IAnswerPipeline
{
    private readonly ITieredPassageSearch _passageSearch;
    private readonly QualityTrackingDomainService _qualityTrackingService;
    private readonly ChatContextDomainService _chatContextService;
    private readonly IChatThreadRepository _chatThreadRepository;
    private readonly IPdfDocumentRepository _pdfDocumentRepository;
    private readonly IVectorDocumentRepository _vectorDocumentRepository;
    private readonly ILlmService _llmService;
    private readonly IAiResponseCacheService _cache;
    private readonly IPublishedAgentProfileReader _profileReader;
    private readonly ILanguageDetectionService _languageDetection;
    private readonly InlineCitationMatcherService _citationMatcher;
    private readonly IIntentClassifierService _intentClassifier;
    private readonly IAnswerPreconditions _preconditions;
    private readonly IMechanicCardProvider _mechanicCardProvider;
    private readonly IFeatureFlagService _featureFlags;
    private readonly ICitedPageTrust _pageTrust;
    private readonly IContinuationTokenStore _continuations;
    private readonly IChatAnswerRecorder _answerRecorder;
    private readonly ILogger<AnswerPipeline> _logger;
    private readonly TimeProvider _timeProvider;

    public AnswerPipeline(
        ITieredPassageSearch passageSearch,
        QualityTrackingDomainService qualityTrackingService,
        ChatContextDomainService chatContextService,
        IChatThreadRepository chatThreadRepository,
        IPdfDocumentRepository pdfDocumentRepository,
        IVectorDocumentRepository vectorDocumentRepository,
        ILlmService llmService,
        IAiResponseCacheService cache,
        IPublishedAgentProfileReader profileReader,
        ILanguageDetectionService languageDetection,
        InlineCitationMatcherService citationMatcher,
        IIntentClassifierService intentClassifier,
        IAnswerPreconditions preconditions,
        IMechanicCardProvider mechanicCardProvider,
        IFeatureFlagService featureFlags,
        ICitedPageTrust pageTrust,
        IContinuationTokenStore continuations,
        IChatAnswerRecorder answerRecorder,
        ILogger<AnswerPipeline> logger,
        TimeProvider? timeProvider = null)
    {
        _passageSearch = passageSearch ?? throw new ArgumentNullException(nameof(passageSearch));
        _qualityTrackingService = qualityTrackingService ?? throw new ArgumentNullException(nameof(qualityTrackingService));
        _chatContextService = chatContextService ?? throw new ArgumentNullException(nameof(chatContextService));
        _chatThreadRepository = chatThreadRepository ?? throw new ArgumentNullException(nameof(chatThreadRepository));
        _pdfDocumentRepository = pdfDocumentRepository ?? throw new ArgumentNullException(nameof(pdfDocumentRepository));
        _vectorDocumentRepository = vectorDocumentRepository ?? throw new ArgumentNullException(nameof(vectorDocumentRepository));
        _llmService = llmService ?? throw new ArgumentNullException(nameof(llmService));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _profileReader = profileReader ?? throw new ArgumentNullException(nameof(profileReader));
        _languageDetection = languageDetection ?? throw new ArgumentNullException(nameof(languageDetection));
        _citationMatcher = citationMatcher ?? throw new ArgumentNullException(nameof(citationMatcher));
        _intentClassifier = intentClassifier ?? throw new ArgumentNullException(nameof(intentClassifier));
        _preconditions = preconditions ?? throw new ArgumentNullException(nameof(preconditions));
        _mechanicCardProvider = mechanicCardProvider ?? throw new ArgumentNullException(nameof(mechanicCardProvider));
        _featureFlags = featureFlags ?? throw new ArgumentNullException(nameof(featureFlags));
        _pageTrust = pageTrust ?? throw new ArgumentNullException(nameof(pageTrust));
        _continuations = continuations ?? throw new ArgumentNullException(nameof(continuations));
        _answerRecorder = answerRecorder ?? throw new ArgumentNullException(nameof(answerRecorder));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async IAsyncEnumerable<RagStreamingEvent> StreamAsync(
        AnswerRequest query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // #5367: la domanda nel thread porta l'istante in cui è stata fatta, non quello in cui la risposta è finita.
        var askedAt = _timeProvider.GetUtcNow().UtcDateTime;

        // #4389 (decisione 5): una continuazione risponde alla domanda della risposta tagliata, letta
        // dal gettone. Vale per la validazione, la lingua, la cache, il recupero e il prompt: il client
        // la manda vuota, e con la domanda vuota la lingua la decideva l'interfaccia e il recupero
        // cercava «».
        // #5399: anche il thread, da cui vengono cronologia e intento e in cui si salva: quello della risposta tagliata,
        // non il chatId della richiesta. Un gettone senza thread vuol dire nessuna cronologia e intento auto, come la
        // prima metà.
        if (query.Continuation is { } continuation)
        {
            query = query with { Query = continuation.OriginalQuery, ThreadId = continuation.ThreadId };
        }

        // Bug B5: streaming QA must enforce per-game RAG access before any retrieval/LLM work
        // (mirror AskQuestionQueryHandler). Without this, any authenticated user could stream-QA
        // a non-public game's KB. Enforced only when the endpoint threads the authenticated
        // identity (UserId present) and the game id is a valid Guid.
        // Issue #4137: the identity is required on the query now, so this is no longer
        // conditional on its presence - only on the game id being a Guid, which is a
        // shape question, not an authorization one.
        if (Guid.TryParse(query.GameId, out var accessGameId))
        {
            await _preconditions.EnsureCanAskAboutGameAsync(
                query.UserId, query.UserRole, accessGameId, cancellationToken).ConfigureAwait(false);
        }

        // Passo 2 di D3: la quota del piano. Prima della cache, perché anche una risposta servita
        // dalla cache è una domanda; non lancia, perché lo stream lo dice con un evento.
        // #4169 (6c-3): una prova della bozza non è una domanda dell'admin, e non conta.
        // #4389 (fase 3, decisione d di #4168): nemmeno una continuazione. Per l'utente è la stessa
        // risposta, tagliata da noi, e la sua domanda è già stata contata; non la ferma una quota
        // finita dopo. Si può perché il gettone è del server, legato a chi chiede e al gioco, e si
        // spende una volta (fase 2). Restano il possesso qui sopra, il tetto globale del gateway e il
        // limite delle risposte aperte (#4388), sulla rotta. Questa quota è quella che registrano
        // alla consegna tutti e due i percorsi, la cache e il modello.
        var quota = query.Trial is null && query.Continuation is null
            ? await _preconditions.CheckQuotaAsync(query.UserId, cancellationToken).ConfigureAwait(false)
            : new AnswerQuota(query.UserId, 0, 0, Exceeded: false, Counts: false);
        if (quota.Exceeded)
        {
            yield return CreateEvent(StreamingEventType.Error, quota.ToStreamingError());
            yield break;
        }

        // Issue #1445: Use centralized query validation. #4389: a continuation is validated too — its
        // question is the original one, never empty.
        var queryError = QueryValidator.ValidateQuery(query.Query);
        if (queryError != null)
        {
            yield return CreateEvent(StreamingEventType.Error,
                new StreamingError(queryError, "INVALID_QUERY"));
            yield break;
        }

        // Passo 0 di D2: la versione pubblicata, letta una volta. Quella che si usa è quella che si registra.
        // #4169 (6c-3): nella prova la versione è la bozza, e si registra quella.
        var profile = query.Trial is { } trial
            ? new PublishedAgentProfile(trial.VersionId, trial.VersionNumber, trial.Content)
            : await TryReadProfileAsync(cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            yield return CreateEvent(StreamingEventType.Error, new StreamingError(
                "The AI agent is not configured yet. Please try again later.", AgentProfileNotPublishedException.Code));
            yield break;
        }

        var language = AnswerLanguageResolver.Resolve(_languageDetection, query.Query, query.AcceptLanguage);

        _logger.LogInformation(
            "Starting streaming QA for game {GameId} with agent profile v{ProfileVersion} ({ProfileVersionId}), language {Language} ({LanguageSource}), query: {Query}",
            query.GameId, profile.VersionNumber, profile.VersionId, language.Language, language.Source, query.Query);

        // R1 (issue #3416, ADR-088): resolve approved mechanic-card claims to inject as authoritative
        // context. Feature-flag gated (default off), best-effort. Computed here — above the cache and
        // the NO_RESULTS exit — so the claim block still answers when retrieval is empty (spec §6.1).
        var verifiedBlock = await ResolveVerifiedRulesBlockAsync(query, cancellationToken).ConfigureAwait(false);
        var injectClaims = !verifiedBlock.IsEmpty;

        // Check cache first - if cached, return it as streaming events.
        // R1: skip the semantic cache when injecting (the (game,query) key carries no card fingerprint,
        // so a cached no-card answer must not shadow, nor a claim answer replay after suppression — §6.2).
        // #4279: the history of the thread, read BEFORE the cache. It goes into the prompt, so it
        // goes into the key: the cache is shared by every user, and an answer shaped by one
        // conversation must not be served to a question asked in another, or in none.
        var thread = await LoadChatThreadContextAsync(
            query.ThreadId, query.GameId, query.UserId, query.Continuation?.AnswerMessageId, cancellationToken)
            .ConfigureAwait(false);
        var chatHistoryContext = thread.History;

        var cacheKey = QaCacheKey(query, profile, language.Language, chatHistoryContext, thread.Intent);
        // #4169 (6c-3): una bozza cambia contenuto tenendo lo stesso id, quindi la sua prova non legge
        // né scrive la cache: una risposta salvata sotto quell'id sarebbe di un contenuto vecchio.
        // #5247: nemmeno una continuazione: il suo seguito si raccorda con la parte mostrata (ContinuationJoiner),
        // e uno servito dalla cache perderebbe la sostituzione della riga incompleta.
        // #5281: an asker with PDFs of their own on the game that are not public may get an answer built on them, which
        // the cache shared by the game must not keep, nor may a cached answer built without them hide them from the asker.
        var ownNonPublicPdfs = Guid.TryParse(query.GameId, out var cacheGameId)
            && await _pdfDocumentRepository.HasOwnNonPublicPdfsAsync(cacheGameId, query.UserId, cancellationToken).ConfigureAwait(false);
        var skipCache = injectClaims || query.Trial is not null || query.Continuation is not null || ownNonPublicPdfs;
        var cachedResponse = skipCache
            ? null
            : await _cache.GetAsync<QaResponse>(cacheKey, cancellationToken).ConfigureAwait(false);

        if (cachedResponse != null)
        {
            _logger.LogInformation("Returning cached QA response as stream for game {GameId}", query.GameId);

            // Emit state update
            yield return CreateEvent(StreamingEventType.StateUpdate,
                new StreamingStateUpdate("Retrieved from cache"));

            // Emit citations — SP-C (#3407): STRIP regions/char offsets from cache-served snippets.
            // The QA cache key carries what shapes the answer (see QaCacheKey) but NOT the user or
            // the copyright tier, so a
            // Full-tier user's cached Full-gated regions must NOT be replayed to a later Protected-tier
            // user (DA-4). Regions are transient per-request data; fresh, correctly-gated regions are
            // emitted only on a cache MISS. Cache hits gracefully fall back to the text-quote highlight.
            // #4819: the cache outlives the decision about a page (#4782). An entry written before it, or before a
            // document was extracted again, would carry a page nobody can vouch for for a day: it is asked about again.
            var servedSnippets = await WithoutUnreliablePagesAsync(cachedResponse.snippets, cancellationToken)
                .ConfigureAwait(false);
            yield return CreateEvent(StreamingEventType.Citations,
                new StreamingCitations(StripRegions(servedSnippets)));

            // Emit answer as tokens (simulate streaming for consistency).
            // #3850: le voci scritte prima della correzione portano la rinuncia in inglese.
            var cachedAnswer = RulebookRefusal.Localize(cachedResponse.answer, language.Language);
            var words = cachedAnswer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // #5367: il testo che il client compone dai token, quello che si salva.
            var replayed = string.Join(' ', words);
            for (int i = 0; i < words.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var token = i == 0 ? words[i] : " " + words[i];
                yield return CreateEvent(StreamingEventType.Token, new StreamingToken(token));

                // Small delay to simulate streaming (use Task.Delay directly to avoid FakeTimeProvider issues in tests)
                if (i < words.Length - 1)
                {
                    await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                }
            }

            // La risposta è stata consegnata: si conta, prima di Complete — un client che smette
            // di leggere a Complete la sua risposta l'ha avuta.
            await _preconditions.RecordAnswerDeliveredAsync(quota, cancellationToken).ConfigureAwait(false);

            // #5367: dalla cache non c'è InlineCitation, quindi i riferimenti vengono dai passaggi serviti. La quota
            // si conta anche se il client se n'è andato all'ultima parola, ma il salvataggio guarda l'annullamento:
            // lo scambio che il client ha tolto dallo schermo con «Ferma» non si salva.
            var cachedReferences = await ReferencesForAsync(
                replayed, [], servedSnippets, query, cancellationToken).ConfigureAwait(false);
            // Una continuazione non passa mai dalla cache, quindi qui non c'è raccordo.
            var recordedFromCache = await RecordInThreadAsync(
                query, askedAt, replayed, joiner: null, cachedReferences, profile.VersionId, language.Language,
                cancellationToken).ConfigureAwait(false);

            // Emit complete
            yield return CreateEvent(StreamingEventType.Complete,
                new StreamingComplete(
                    0, // Not applicable for QA
                    cachedResponse.promptTokens,
                    cachedResponse.completionTokens,
                    cachedResponse.totalTokens,
                    cachedResponse.confidence,
                    // La chiave della cache contiene versione e lingua: la risposta servita e' di queste.
                    ProfileVersionId: profile.VersionId,
                    Language: language.Language,
                    GroundingStatus: AnswerGrounding.WireOf(cachedAnswer, cachedResponse.snippets.Count))
                {
                    AnswerMessageId = recordedFromCache?.AnswerMessageId,
                    References = WireOf(recordedFromCache?.References ?? cachedReferences),
                });

            yield break;
        }

        // Stream fresh QA response
        await foreach (var evt in AskStreamInternalAsync(
            query, askedAt, profile, language.Language, verifiedBlock, thread, cacheKey, quota, ownNonPublicPdfs, cancellationToken).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    private async IAsyncEnumerable<RagStreamingEvent> AskStreamInternalAsync(
        AnswerRequest query,
        DateTime askedAt,
        PublishedAgentProfile profile,
        string language,
        VerifiedRulesBlock verifiedBlock,
        ChatThreadContext thread,
        string cacheKey,
        AnswerQuota quota,
        bool ownNonPublicPdfs,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var injectClaims = !verifiedBlock.IsEmpty;
        // #4169 (6c-3): né le risposte con le regole iniettate né le prove della bozza vanno in cache.
        // #5247: nemmeno una continuazione: il suo seguito si raccorda con la parte mostrata (ContinuationJoiner),
        // e uno servito dalla cache perderebbe la sostituzione della riga incompleta.
        var skipCache = injectClaims || query.Trial is not null || query.Continuation is not null || ownNonPublicPdfs;
        var startTime = _timeProvider.GetUtcNow();

        // Step 0: Check if documents are still being processed
        var gameGuid = Guid.Parse(query.GameId);

        // #4243: the client names documents by vector document id (GameDocumentDto.Id), the retrieval
        // filters by PDF id. Translated once, here, for the readiness check and for both arms.
        var pdfFilter = await ResolvePdfFilterAsync(gameGuid, query.DocumentIds, cancellationToken).ConfigureAwait(false);
        // #5281: the readiness counts the PDFs the retrieval reads for this asker, the public ones and theirs.
        var readiness = await CheckDocumentsReadyAsync(gameGuid, pdfFilter, PdfViewer.Of(query.UserId), cancellationToken).ConfigureAwait(false);
        if (!readiness.CanAnswer)
        {
            _logger.LogInformation(
                "Documents not ready for game {GameId}: {InProgress} in progress, {Failed} failed, of {Total}",
                query.GameId, readiness.InProgress, readiness.Failed, readiness.Total);
            yield return CreateEvent(StreamingEventType.Error, new StreamingError(
                readiness.ErrorMessage!, readiness.ErrorCode));
            yield break;
        }

        // Step 1: Perform search and build citations
        yield return CreateEvent(StreamingEventType.StateUpdate,
            new StreamingStateUpdate("Searching knowledge base..."));

        var (searchSuccess, snippets, domainSearchResults, searchConfidence) = await PerformSearchAndBuildCitationsAsync(
            query.GameId, query.Query, pdfFilter, query.UserId, profile.Content, language, cancellationToken).ConfigureAwait(false);

        // R1 (spec §6.1): the NO_RESULTS exit is skipped when an approved-claim block is present — the
        // claims become the answer source in the retrieval-miss case (e.g. Catan/TM "Setup per N").
        if (!searchSuccess && !injectClaims)
        {
            // #3850: il gemello della rinuncia, nella lingua della risposta. La chat mostra il
            // messaggio del backend per i codici che non conosce, e NO_RESULTS è fra questi.
            yield return CreateEvent(StreamingEventType.Error,
                new StreamingError(RulebookRefusal.NoResultsTextFor(language), "NO_RESULTS"));
            yield break;
        }

        // Normalize retrieval outputs for the claims-only path (empty search but claims present).
        var ragSnippets = snippets ?? new List<Snippet>();
        var confidence = searchConfidence ?? Confidence.Zero;
        var domainResults = domainSearchResults ?? new List<Domain.Entities.SearchResult>();

        // R1 (spec §7.4): claim citations (PdfId/PdfPage + verbatim Quote) ride the same citation channel,
        // emitted for display but NOT fed to the LLM context (the prompt uses the reformulated Claim via
        // verifiedBlock, never the Quote — §7.2 copyright). Claim snippets carry no regions (not Full-gated).
        // #5367 (D5): the Quote travels in the snippet text only inside the server; QaStreamWire.ForClient
        // drops it from the Citations event of the chat, as it drops the text of every passage.
        var claimSnippets = injectClaims ? BuildClaimSnippets(verifiedBlock) : new List<Snippet>();
        var allSnippets = claimSnippets.Count == 0 ? ragSnippets : ragSnippets.Concat(claimSnippets).ToList();

        yield return CreateEvent(StreamingEventType.Citations,
            new StreamingCitations(allSnippets));

        // Step 2: the chat thread context was read before the cache (it is part of the cache key).

        // Step 3: Build LLM prompts with context
        yield return CreateEvent(StreamingEventType.StateUpdate,
            new StreamingStateUpdate("Generating answer..."));

        var (systemPrompt, userPrompt) = BuildLlmPrompts(
            profile.Content, language, query.Query, ragSnippets, thread.History,
            query.ResponseStyle, query.Continuation?.PartialAnswer, verifiedBlock, thread.Intent, query.ReferencesAttached);

        // Step 4: Stream tokens from LLM.
        // #3850: la rinuncia esce nella lingua della risposta. Il localizzatore trattiene solo ciò che
        // potrebbe ancora diventare la frase inglese; il suo Delivered è il testo che l'utente legge,
        // e quello si salva. tokenCount resta il conteggio dei pezzi del modello.
        var answerText = new RefusalStreamLocalizer(language);
        // #5247: il seguito di «Continua» passa anche dal raccordo, dopo il localizzatore. Il suo Delivered è il
        // testo che si accoda, dopo l'eventuale sostituzione della riga incompleta.
        var joiner = query.Continuation is { } continuationOfThis
            ? new ContinuationJoiner(continuationOfThis.PartialAnswer)
            : null;
        var tokenCount = 0;
        LlmUsage? llmUsage = null;
        LlmCost? llmCost = null;
        string? llmFinishReason = null;

        // Passo 6: modello, riserva e parametri dalla versione pubblicata; fallback prima del primo
        // token e circuit breaker stanno nel gateway (#4217).
        var answerRequest = new LlmAnswerRequest(
            systemPrompt,
            userPrompt,
            profile.Content.PrimaryModelId,
            profile.Content.FallbackModelId,
            (double)profile.Content.Temperature,
            profile.Content.MaxResponseTokens,
            profile.VersionId,
            Source: query.Trial is null ? RequestSource.RagPipeline : RequestSource.AdminOperation);

        await foreach (var chunk in _llmService.GenerateAnswerStreamAsync(answerRequest, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // #4166 (ADR-095 D6): il gateway non ha fatto partire la chiamata (tetto di spesa, quota,
            // modello fuori catalogo). L'utente riceve il motivo invece di una risposta vuota, e
            // nulla finisce nella cache.
            // #3850: anche su AI_STREAM_INTERRUPTED si esce senza Complete() del localizzatore né del
            // raccordo, e ciò che trattenevano non esce. Va bene: il localizzatore trattiene sempre un
            // inizio della frase inglese della rinuncia, il raccordo (#5247) solo testo che ripete la
            // riga già a schermo, e una risposta interrotta la chat non la salva.
            if (chunk.ErrorCode is not null)
            {
                yield return CreateEvent(StreamingEventType.Error,
                    new StreamingError(chunk.ErrorMessage ?? "The AI call was not made.", chunk.ErrorCode));
                yield break;
            }

            // ISSUE-1725: Handle final chunk with usage metadata
            if (chunk.IsFinal && chunk.Usage != null && chunk.Cost != null)
            {
                llmUsage = chunk.Usage;
                llmCost = chunk.Cost;
                if (!string.IsNullOrEmpty(chunk.FinishReason))
                    llmFinishReason = chunk.FinishReason;
                _logger.LogInformation(
                    "Streaming usage received: {PromptTokens}p + {CompletionTokens}c = {TotalTokens}t (${Cost:F6}), FinishReason: {FinishReason}",
                    llmUsage.PromptTokens, llmUsage.CompletionTokens, llmUsage.TotalTokens, llmCost.TotalCost, llmFinishReason);
                continue;
            }

            // Capture finish reason from any chunk that has it
            if (chunk.IsFinal && !string.IsNullOrEmpty(chunk.FinishReason))
                llmFinishReason = chunk.FinishReason;

            // Regular content chunk
            if (!string.IsNullOrEmpty(chunk.Content))
            {
                tokenCount++;
                var visible = answerText.Push(chunk.Content);
                foreach (var streamed in Joined(joiner, visible))
                {
                    yield return streamed;
                }
            }
        }

        var heldBack = answerText.Complete();
        foreach (var streamed in Joined(joiner, heldBack, streamEnded: true))
        {
            yield return streamed;
        }

        var delivered = joiner?.Delivered ?? answerText.Delivered;
        var answer = delivered.Trim();
        var truncated = string.Equals(llmFinishReason, "length", StringComparison.Ordinal);

        // Step 5: Calculate quality metrics, cache response, emit completion.
        // R1: never cache a claim-injected answer (the (game,query) key carries no card fingerprint, §6.2).
        // #5245: nor an answer cut short by length. The key does not carry the user, so the next asker read the
        // first half from the cache for a day, with no «Continua»: the token is issued only on this path. Each
        // asker now gets the model's answer and, if it is cut again, a token of their own.
        var overallConfidence = await CalculateAndCacheResponseAsync(
            answer, ragSnippets, domainResults, confidence,
            tokenCount, cacheKey, llmUsage, llmCost, skipCache || truncated, cancellationToken).ConfigureAwait(false);

        // La risposta è stata consegnata per intero: si conta. Un rifiuto del gateway o
        // un'interruzione a metà escono prima di qui, e non contano. Nemmeno una risposta vuota, né
        // una che nessuno legge più: il client se n'è andato e lo stream è finito senza lanciare.
        if (answer.Length > 0 && !cancellationToken.IsCancellationRequested)
        {
            await _preconditions.RecordAnswerDeliveredAsync(quota, cancellationToken).ConfigureAwait(false);
        }

        // Inline citation matches (over RAG + claim citations, so [Vk] claim markers can match too).
        // Le posizioni sono sul testo che il client ha ricevuto. #5367: calcolate prima del Complete, perché ne
        // vengono i riferimenti che il Complete porta e che si salvano (D3); l'evento esce dopo, come prima.
        var inlineCitations = _citationMatcher.Match(delivered, allSnippets);
        var references = await ReferencesForAsync(
            answer, inlineCitations, allSnippets, query, cancellationToken).ConfigureAwait(false);
        var recorded = await RecordInThreadAsync(
            query, askedAt, answer, joiner, references, profile.VersionId, language, cancellationToken)
            .ConfigureAwait(false);

        // #5367: il Complete porta i riferimenti salvati. Per una continuazione sono quelli della risposta intera, che
        // il client mette al posto di quella tagliata: i suoi, poi i nuovi.
        yield return CreateEvent(StreamingEventType.Complete,
            new StreamingComplete(0, 0, tokenCount, tokenCount, overallConfidence.Value,
                ProfileVersionId: profile.VersionId,
                Language: language,
                GroundingStatus: AnswerGrounding.WireOf(answer, allSnippets.Count))
            {
                AnswerMessageId = recorded?.AnswerMessageId,
                References = WireOf(recorded?.References ?? references),
            });

        if (inlineCitations.Count > 0)
            yield return CreateEvent(StreamingEventType.InlineCitation, new StreamingInlineCitations(inlineCitations));

        // #4389: «Continua» per una risposta tagliata per lunghezza. Il gettone è un id opaco; ciò che
        // serve a proseguire resta sul server, legato a chi ha chiesto e al gioco. Non c'è gettone per
        // una risposta vuota (non c'è niente da proseguire), né per una risposta che è già una
        // continuazione: una sola per risposta, o «Continua» diventerebbe generazione senza limite.
        // Se Redis non risponde l'id non c'è, e la risposta esce senza «Continua» (decisione 2).
        // #5367: se la risposta tagliata si è salvata, il gettone porta il suo messaggio: la continuazione lo prolunga.
        if (truncated
            && answer.Length > 0
            && query.Continuation is null)
        {
            var continuationToken = await _continuations.IssueAsync(
                new ContinuationGrant(
                    query.UserId, gameGuid, query.ThreadId, query.Query, delivered, recorded?.AnswerMessageId),
                cancellationToken).ConfigureAwait(false);
            if (continuationToken is not null)
            {
                yield return CreateEvent(StreamingEventType.ContinuationAvailable, new StreamingContinuation(continuationToken, "max_tokens_reached"));
            }
        }

        // Record metrics
        var duration = (_timeProvider.GetUtcNow() - startTime).TotalMilliseconds;
        MeepleAiMetrics.RecordRagRequest(duration, query.GameId, true);
        MeepleAiMetrics.TokensUsed.Record(tokenCount,
            new System.Diagnostics.TagList { { "game.id", query.GameId }, { "operation", "qa-stream" } });
        MeepleAiMetrics.ConfidenceScore.Record(overallConfidence.Value,
            new System.Diagnostics.TagList { { "game.id", query.GameId }, { "operation", "qa-stream" } });
    }

    /// <summary>
    /// #5367 (D2, D3): i riferimenti al manuale di una risposta. Si chiede al repository quali dei PDF nominati dalle
    /// corrispondenze in linea e dai passaggi esistono e chi chiede può leggere (<see cref="PdfVisibility.VisibleTo"/>):
    /// un id che non è un PDF, come quello del documento vettoriale su cui ricade una citazione, cade qui. Poi la regola
    /// di <see cref="AnswerReferences.Select"/>. #5398: del PDF si leggono solo gli id, non la riga intera.
    /// </summary>
    /// <returns>
    /// I riferimenti. Se la lettura dei PDF fallisce, un elenco vuoto: si legge dopo l'ultimo token, con la risposta già
    /// letta e la quota già contata, e come per il registro un guasto qui non deve diventare un errore dello stream, che
    /// toglierebbe la risposta dallo schermo. Si registra come errore, e la risposta esce senza riferimenti e si salva
    /// lo stesso (<see cref="RecordInThreadAsync"/>): il thread tiene ciò che l'utente ha visto, e una risposta non
    /// salvata mancherebbe alla domanda successiva dello stesso thread. L'annullamento risale.
    /// </returns>
    private async Task<IReadOnlyList<AnswerReference>> ReferencesForAsync(
        string answer,
        IReadOnlyList<InlineCitationMatch> inline,
        IReadOnlyList<Snippet> passages,
        AnswerRequest query,
        CancellationToken cancellationToken)
    {
        var candidates = AnswerReferences.CandidatePdfIds(inline, passages);
        var readable = new HashSet<Guid>();
        if (candidates.Count > 0)
        {
            var viewer = PdfViewer.Of(query.UserId);
            try
            {
                readable.UnionWith(await _pdfDocumentRepository
                    .FindIdsVisibleToAsync(candidates, viewer, cancellationToken).ConfigureAwait(false));
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The thread where the answer is saved: for «Continua» the token's, which StreamAsync put in the query.
                _logger.LogError(
                    ex,
                    "The manual references of the answer to user {UserId} in game {GameId}, thread {ThreadId}, could not be read ({PdfCount} PDFs named): the answer goes out without them",
                    query.UserId, query.GameId, query.ThreadId, candidates.Count);
                return [];
            }
#pragma warning restore CA1031
        }

        return AnswerReferences.Select(answer, inline, passages, readable);
    }

    /// <summary>
    /// #5367 (D1): salva nel thread, se c'è da salvare: una risposta non vuota che il client sta ancora leggendo. I
    /// <paramref name="references"/> sono quelli che l'utente ha visto, anche nessuno quando non si sono potuti leggere
    /// (vedi <see cref="ReferencesForAsync"/>): la risposta si salva lo stesso. Una domanda va in fondo al thread
    /// nominato dalla richiesta. Il seguito di «Continua» prolunga invece la risposta che il gettone nomina, nel thread
    /// del gettone, con il testo intero che il client ha a schermo (<see cref="ContinuationJoiner.Whole"/>): il
    /// <c>chatId</c> della richiesta non conta, e il gettone di una risposta che non si è salvata non scrive niente. Se
    /// il thread può ricevere ciò che si salva lo decide il registro, che lo rilegge; null quando non salva. Il
    /// raccordo (<c>joiner</c>) c'è solo per «Continua».
    /// </summary>
    private async Task<RecordedAnswer?> RecordInThreadAsync(
        AnswerRequest query,
        DateTime askedAt,
        string answer,
        ContinuationJoiner? joiner,
        IReadOnlyList<AnswerReference> references,
        Guid profileVersionId,
        string language,
        CancellationToken cancellationToken)
    {
        if (answer.Length == 0
            || cancellationToken.IsCancellationRequested
            || !Guid.TryParse(query.GameId, out var gameId))
        {
            return null;
        }

        if (query.Continuation is not null)
        {
            // Una continuazione passa sempre dal raccordo: non la serve mai la cache.
            return query.Continuation is { ThreadId: { } continuedThreadId, AnswerMessageId: { } answerMessageId }
                ? await _answerRecorder.RecordContinuationAsync(
                    new ContinuationToRecord(
                        continuedThreadId, query.UserId, gameId, answerMessageId, joiner!.Whole, references),
                    cancellationToken).ConfigureAwait(false)
                : null;
        }

        if (query.ThreadId is not { } threadId)
        {
            return null;
        }

        return await _answerRecorder.RecordAnswerAsync(
            new ChatAnswerToRecord(
                threadId,
                query.UserId,
                gameId,
                query.Query,
                askedAt,
                answer,
                _timeProvider.GetUtcNow().UtcDateTime,
                references,
                profileVersionId,
                language),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// #5367: i riferimenti come li porta il Complete, che in questo percorso porta sempre <c>references</c>, anche
    /// vuoto.
    /// </summary>
    private static List<StreamingAnswerReference> WireOf(IReadOnlyList<AnswerReference> references) =>
        references.Select(reference => new StreamingAnswerReference(reference.PdfId, reference.Page)).ToList();

    /// <summary>
    /// Performs vector search and builds citations from results.
    /// Returns (success, snippets, domainResults, confidence).
    /// </summary>
    private async Task<(bool success, List<Snippet>? snippets, List<Domain.Entities.SearchResult>? domainResults, Confidence? searchConfidence)> PerformSearchAndBuildCitationsAsync(
        string gameId,
        string queryText,
        IReadOnlyList<Guid>? pdfDocumentIds,
        Guid userId,
        AgentProfileContent profile,
        string language,
        CancellationToken cancellationToken)
    {
        // Passi 3, 4 e 7: recupero, reranking e tier delle citazioni (#4410, E1). Un filtro per documenti
        // che non nomina nessun documento del gioco (#4243) non trova niente.
        var passages = await _passageSearch.SearchAsync(
            // #5281: the public PDFs and the asker's.
            new AnswerRetrievalRequest(Guid.Parse(gameId), queryText, PdfViewer.Of(userId), pdfDocumentIds),
            profile, language, userId, cancellationToken).ConfigureAwait(false);
        if (passages.IsEmpty)
        {
            return (false, null, null, null);
        }

        var searchResults = passages.Results;

        // Map search results to domain entities for quality tracking
        var domainSearchResults = searchResults.Select(sr => new Domain.Entities.SearchResult(
            id: Guid.NewGuid(),
            vectorDocumentId: Guid.Parse(sr.VectorDocumentId),
            textContent: sr.TextContent,
            pageNumber: Math.Max(1, sr.PageNumber),
            relevanceScore: new Confidence(sr.RelevanceScore),
            rank: sr.Rank,
            searchMethod: sr.SearchMethod ?? "hybrid"
        )).ToList();

        // Calculate search confidence
        var searchConfidence = _qualityTrackingService.CalculateSearchConfidence(domainSearchResults);

        // SP-C (#3407): the citations carry the pdf id (Issue #W) and the copyright tier resolved for the
        // asker (TieredPassageSearch). Here the verbatim excerpt stays and the region overlay is gated to
        // Full — StreamQa previously emitted verbatim text with NO gate (a leak, #447/DA-4).
        // #4819: a document that cannot tell its pages apart (#4782) is cited without one. The same list grounds
        // the prompt below and feeds the inline-citation matcher, so neither writes a page it cannot vouch for.
        var withoutAPage = await _pageTrust
            .WithoutAPageAsync(passages.Citations.Select(c => c.DocumentId), cancellationToken)
            .ConfigureAwait(false);
        var snippets = passages.Citations.Select(c =>
        {
            var isFull = c.CopyrightTier == CopyrightTier.Full;
            return new Snippet(
                // Verbatim text is preserved for ALL tiers on purpose: this SAME snippets list grounds
                // the LLM prompt (BuildLlmPromptsAsync) and feeds the inline-citation matcher, so
                // redacting it here would starve the model of retrieved context. Only the NEW SP-C
                // region-grounding surface is Full-gated. #5367 (D5): the text does not reach the client of
                // the chat either: QaStreamWire.ForClient drops it from the Citations event of
                // /agents/qa/stream, the last step before serializing, so the pipeline keeps feeding the
                // prompt, the matcher, the follow-ups and the admin log with it.
                c.SnippetPreview,
                $"PDF:{c.DocumentId}",
                withoutAPage.Contains(c.DocumentId) ? null : c.PageNumber,
                0,
                c.RelevanceScore)
            {
                // Region overlay + char offsets are Full-gated: drawing the verbatim region on a
                // Protected doc would leak (DA-4). Null → key omitted (additive-only wire, D-4).
                regions = isFull ? CitationRegion.Parse(c.BoundingBoxesJson) : null,
                charStart = isFull ? c.CharStart : null,
                charEnd = isFull ? c.CharEnd : null,
            };
        }).ToList();

        return (true, snippets, domainSearchResults, searchConfidence);
    }

    /// <summary>
    /// SP-C (#3407): returns a copy of <paramref name="snippets"/> with the Full-gated region-grounding
    /// fields (regions/charStart/charEnd) removed. Used on the cache-hit path because the QA cache is
    /// not keyed by user or copyright tier (see QaCacheKey), so cached regions must never be replayed across
    /// tiers (DA-4). Verbatim text is left intact (its cross-tier caching is pre-existing behavior).
    /// </summary>
    private static IReadOnlyList<Snippet> StripRegions(IReadOnlyList<Snippet> snippets) =>
        snippets.Select(s => s with { regions = null, charStart = null, charEnd = null }).ToList();

    /// <summary>
    /// #4819: the snippets as they can be shown, leaving out the page of those from a document that cannot vouch
    /// for it (#4782). Used on what comes out of the cache; a fresh answer asks while it builds its citations.
    /// </summary>
    private async Task<IReadOnlyList<Snippet>> WithoutUnreliablePagesAsync(
        IReadOnlyList<Snippet> snippets, CancellationToken cancellationToken)
    {
        var withoutAPage = await _pageTrust
            .WithoutAPageAsync(snippets.Select(s => PdfIdOf(s.source)), cancellationToken)
            .ConfigureAwait(false);
        return snippets
            .Select(s => withoutAPage.Contains(PdfIdOf(s.source)) ? s with { page = null } : s)
            .ToList();
    }

    private static string PdfIdOf(string source) =>
        source.StartsWith("PDF:", StringComparison.Ordinal) ? source["PDF:".Length..] : source;

    /// <summary>
    /// What the pipeline takes from the chat thread of the question (for «Continua», the token's, #5399): the history
    /// for the prompt and, since #4404, the intent of the answer. Both come from the same thread and both obey the same
    /// rule — it must be the asker's own, on the same game (#4242) — so a thread that is not theirs shapes nothing.
    /// </summary>
    /// <param name="History">The history to put in the prompt, or empty.</param>
    /// <param name="Intent">One of <see cref="AnswerIntent.All"/>; <c>auto</c> when there is no usable thread.</param>
    private sealed record ChatThreadContext(string History, string Intent)
    {
        public static ChatThreadContext None { get; } = new(string.Empty, AnswerIntent.Auto);
    }

    /// <summary>
    /// Loads chat thread context if ThreadId provided. #5399: for «Continua», <c>historyBefore</c> is the answer being
    /// continued, and the history stops before its question, as the first half saw it
    /// (<see cref="ChatContextDomainService.BuildChatHistoryContext(Domain.Entities.ChatThread, Guid?)"/>); null for a
    /// question.
    /// </summary>
    private async Task<ChatThreadContext> LoadChatThreadContextAsync(
        Guid? threadId,
        string gameId,
        Guid userId,
        Guid? historyBefore,
        CancellationToken cancellationToken)
    {
        if (!threadId.HasValue)
            return ChatThreadContext.None;

        var thread = await _chatThreadRepository.GetByIdAsync(threadId.Value, cancellationToken).ConfigureAwait(false);
        if (thread == null)
            return ChatThreadContext.None;

        // Security (#4242): the history is used only for its owner, and only for its game. The intent of the
        // thread is lent on the same terms (#4404).
        Guid? questionGameId = Guid.TryParse(gameId, out var parsedGameId) ? parsedGameId : null;
        switch (ChatThreadHistoryPolicy.WhyNot(thread, userId, questionGameId))
        {
            case ChatThreadHistoryRefusal.NotTheOwner:
                _logger.LogWarning(
                    "Thread {ThreadId} does not belong to user {UserId}. Ignoring chat history.",
                    threadId.Value, userId);
                return ChatThreadContext.None;
            case ChatThreadHistoryRefusal.AnotherGame:
                _logger.LogWarning(
                    "Thread {ThreadId} belongs to game {ThreadGameId} but query is for game {QueryGameId}. Ignoring chat history.",
                    threadId.Value, thread.GameId, gameId);
                return ChatThreadContext.None;
        }

        // A value outside the list (a retired id, another feature's type) answers as «auto».
        var intent = AnswerIntent.FromStored(thread.AgentType);

        if (_chatContextService.ShouldIncludeChatHistory(thread))
        {
            _logger.LogInformation(
                "Including chat history from thread {ThreadId}: {MessageCount} messages",
                threadId.Value, thread.MessageCount);
            return new ChatThreadContext(_chatContextService.BuildChatHistoryContext(thread, historyBefore), intent);
        }

        return new ChatThreadContext(string.Empty, intent);
    }

    /// <summary>
    /// Passo 5: il prompt dalla versione pubblicata (<see cref="AnswerPromptBuilder"/>), con la
    /// cronologia della chat aggiunta al prompt utente. Ritorna (systemPrompt, userPrompt).
    /// </summary>
    private (string systemPrompt, string userPrompt) BuildLlmPrompts(
        AgentProfileContent profile,
        string language,
        string queryText,
        List<Snippet> snippets,
        string chatHistoryContext,
        string? responseStyle,
        string? continuationContext,
        VerifiedRulesBlock verifiedBlock,
        string intent,
        bool referencesAttached)
    {
        var context = string.Join("\n\n", snippets.Select(s =>
            // #4819: said outright when the page is not known: a passage without any marker would read as part of
            // the one before it, and the model, asked to cite pages, would have only the example to copy.
            $"[Page {(s.page is { } page ? page.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown")}] {s.text}"));

        // R1 (spec §7.1/D8): approved claims rank above raw RAG context (the stream path has no house rules).
        var hasVerifiedRules = verifiedBlock is { IsEmpty: false };
        if (hasVerifiedRules)
        {
            context = context.Length > 0
                ? $"{verifiedBlock.PromptText}\n\n{context}"
                : verifiedBlock.PromptText;
        }

        // La chat ha sempre uno stile: senza una scelta dell'utente, sintetico.
        // #5408: la chat del gioco mostra i riferimenti al manuale a parte (#5367, D3) e lo dice con il flag: il testo
        // non scrive segni di pagina, qualunque sia lo stile del profilo. Senza il flag decide il profilo.
        var prompt = AnswerPromptBuilder.Build(
            profile, language, context, queryText, responseStyle ?? "concise", continuationContext, hasVerifiedRules,
            intent: intent, referencesAttached: referencesAttached);

        // Enrich with chat history if available
        var userPrompt = !string.IsNullOrWhiteSpace(chatHistoryContext)
            ? _chatContextService.EnrichPromptWithHistory(prompt.UserPrompt, chatHistoryContext)
            : prompt.UserPrompt;

        _logger.LogDebug(
            "Answer prompt in {PromptLanguage} for an answer in {Language}, responseStyle {ResponseStyle}",
            prompt.PromptLanguage, language, responseStyle ?? "concise");

        return (prompt.SystemPrompt, userPrompt);
    }

    /// <summary>
    /// Calculates quality metrics, caches response, and records LLM usage.
    /// </summary>
    private async Task<Confidence> CalculateAndCacheResponseAsync(
        string answer,
        List<Snippet> snippets,
        List<Domain.Entities.SearchResult> domainSearchResults,
        Confidence searchConfidence,
        int tokenCount,
        string cacheKey,
        LlmUsage? llmUsage,
        LlmCost? llmCost,
        bool skipCache,
        CancellationToken cancellationToken)
    {
        // ISSUE-1725: Record LLM token usage with OpenTelemetry GenAI semantic conventions
        if (llmUsage != null && llmCost != null)
        {
            Api.Observability.MeepleAiMetrics.RecordLlmTokenUsage(
                promptTokens: llmUsage.PromptTokens,
                completionTokens: llmUsage.CompletionTokens,
                totalTokens: llmUsage.TotalTokens,
                modelId: llmCost.ModelId,
                provider: llmCost.Provider,
                operationDurationMs: null,
                costUsd: llmCost.TotalCost);
        }

        // Calculate quality metrics
        var llmConfidence = _qualityTrackingService.CalculateLlmConfidence(answer, domainSearchResults);
        var overallConfidence = _qualityTrackingService.CalculateOverallConfidence(
            searchConfidence,
            llmConfidence);

        // Build and cache response — SP-C (#3407): NEVER cache the Full-gated regions/char offsets.
        // The cache key does not carry the user or the copyright tier, so caching gated data risks a
        // cross-tier replay leak (DA-4). Fresh, correctly-gated regions are emitted per-request on a
        // cache MISS; cache hits fall back to the text-quote highlight. (StripRegions on the read path
        // stays as defense-in-depth for any entry cached before this line shipped.)
        var response = new QaResponse(
            answer,
            StripRegions(snippets),
            0,
            tokenCount,
            tokenCount,
            overallConfidence.Value,
            null);

        // R1 (spec §6.2): claim-injected answers are never cached ((game,query) key has no card fingerprint).
        if (!skipCache)
        {
            await _cache.SetAsync(cacheKey, response, 86400, cancellationToken).ConfigureAwait(false);
        }

        return overallConfidence;
    }

    /// <summary>
    /// R1 (spec §6.1/§8): resolves the approved-claim block to inject for this query, gated by the
    /// feature flag (default off) and best-effort. Returns Empty when disabled, no section matches the
    /// intent, the game id is malformed, or no active card exists (fail-open to raw RAG).
    /// </summary>
    private async Task<VerifiedRulesBlock> ResolveVerifiedRulesBlockAsync(
        AnswerRequest query, CancellationToken cancellationToken)
    {
        var flagRole = Enum.TryParse<UserRole>(query.UserRole, ignoreCase: true, out var parsedRole)
            ? parsedRole : (UserRole?)null;
        if (!await _featureFlags.IsEnabledAsync(FeatureFlagConstants.MechanicCardInjectionKey, flagRole)
                .ConfigureAwait(false))
        {
            return VerifiedRulesBlock.Empty;
        }

        var v3Ordering = await _featureFlags.IsEnabledAsync(FeatureFlagConstants.MechanicClaimsV3OrderingKey, flagRole)
            .ConfigureAwait(false);
        var sections = MechanicSectionRouter.Route(_intentClassifier.ClassifyIntent(query.Query));
        if (sections.Count == 0 || !Guid.TryParse(query.GameId, out var gameGuid))
        {
            return VerifiedRulesBlock.Empty;
        }

        var card = await _mechanicCardProvider.GetActiveCardAsync(gameGuid, cancellationToken).ConfigureAwait(false);
        return card is null ? VerifiedRulesBlock.Empty : VerifiedRulesRenderer.Render(card, sections, options: new VerifiedRulesRenderOptions(v3Ordering));
    }

    /// <summary>R1 (spec §7.4): claim citations as Snippets — verbatim Quote text, no region overlay.</summary>
    private static List<Snippet> BuildClaimSnippets(VerifiedRulesBlock verifiedBlock) =>
        verifiedBlock.Citations
            .Select(vc => new Snippet(vc.Quote, $"PDF:{vc.PdfId}", vc.PdfPage, 0, 1.0f))
            .ToList();

    /// <summary>
    /// The document filter of the request, as PDF ids. Null when the request does not filter.
    /// </summary>
    /// <remarks>
    /// Issue #4243. The client names documents by <c>VectorDocument.Id</c> (what
    /// <c>GetGameDocumentsQuery</c> returns as <c>GameDocumentDto.Id</c>); the two retrieval arms
    /// compare <c>PdfDocument.Id</c>. Only the vector documents of this game are resolved, so an id
    /// from another game names nothing. The result may be empty: the request filtered, and no
    /// document answers to those ids.
    /// </remarks>
    private async Task<List<Guid>?> ResolvePdfFilterAsync(
        Guid gameId, IReadOnlyList<Guid>? vectorDocumentIds, CancellationToken ct)
    {
        if (vectorDocumentIds is not { Count: > 0 })
        {
            return null;
        }

        var vectorDocs = await _vectorDocumentRepository.FindVectorDocumentsOfGameAfterAccessCheckAsync(gameId, ct).ConfigureAwait(false);
        return vectorDocs
            .Where(vd => vectorDocumentIds.Contains(vd.Id))
            .Select(vd => vd.PdfDocumentId)
            .Distinct()
            .ToList();
    }

    private async Task<DocumentReadiness> CheckDocumentsReadyAsync(
        Guid gameId, List<Guid>? pdfDocumentIds, PdfViewer viewer, CancellationToken ct)
    {
        // #4244: the PDFs of the game, shared or private. Before, only the shared catalogue was
        // looked at, so for a private game this guard passed whatever the state of its PDFs.
        // #5398: only the columns the rule reads, in one query.
        return await _pdfDocumentRepository.ReadinessOfGameAsync(gameId, pdfDocumentIds, viewer, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// La versione pubblicata, o <c>null</c> se il profilo non c'è: un errore esplicito per chi
    /// chiede, mai i valori compilati. Non si può emettere l'evento dentro un catch, da qui il null.
    /// </summary>
    private async Task<PublishedAgentProfile?> TryReadProfileAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _profileReader.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AgentProfileNotPublishedException ex)
        {
            _logger.LogError(ex, "No published agent profile: the answer pipeline refuses the question");
            return null;
        }
    }

    /// <summary>
    /// La chiave della cache delle risposte: il gioco, e l'impronta di tutto ciò che dà forma alla
    /// risposta. La cache è condivisa fra gli utenti, quindi ciò che entra nel prompt e non nella
    /// chiave diventa una risposta servita a chi ha chiesto un'altra cosa:
    /// <list type="bullet">
    ///   <item>la lingua: la risposta in inglese a una domanda breve tornava a chi chiede in italiano;</item>
    ///   <item>la versione del profilo: una pubblicazione restava invisibile fino alla scadenza (24 ore);</item>
    ///   <item>la cronologia del thread (#4279): la risposta nata da una conversazione tornava a chi fa
    ///   la stessa domanda in un'altra, o in nessuna;</item>
    ///   <item>il filtro per documento (#4279): la risposta sull'intero gioco tornava a chi chiede di
    ///   un documento solo;</item>
    ///   <item>la risposta parziale da continuare (#4279): «Continua» manda una domanda vuota, e tutte
    ///   le continuazioni di un gioco avevano la stessa chiave;</item>
    ///   <item>lo stile (#4279): cambia le istruzioni al modello.</item>
    ///   <item>i riferimenti a parte (#5408): tolgono dalle istruzioni lo stile di citazione del profilo.</item>
    /// </list>
    /// Chi aggiunge qualcosa al prompt lo aggiunge qui. Tutto entra nell'hash, così la chiave e i tag
    /// con cui la cache invalida per gioco restano quelli di sempre.
    /// </summary>
    /// <remarks>
    /// #5367: domanda e risposta le salva nel thread il server, a risposta completa. La domanda che si sta
    /// facendo non è quindi ancora nella cronologia, ed entra nel prompt una volta sola, come domanda. Una prima
    /// domanda in chat ha la cronologia vuota, e condivide la chiave, cioè la risposta in cache, con la stessa domanda
    /// fatta in un altro thread o fuori da un thread.
    /// </remarks>
    private string QaCacheKey(
        AnswerRequest query, PublishedAgentProfile profile, string language, string chatHistoryContext, string intent)
    {
        var shape = string.Join(
            '|',
            language,
            profile.VersionId.ToString("N"),
            $"style:{NormalizedResponseStyle(query.ResponseStyle)}",
            // #4404: la forma della risposta scelta nella chat (auto, tutor, secca) entra nel prompt, quindi nella chiave:
            // la risposta del tutor non deve tornare a chi ha chiesto «auto».
            $"intent:{intent}",
            $"history:{Fingerprint(chatHistoryContext)}",
            $"documents:{Fingerprint(DocumentFilterOf(query.DocumentIds))}",
            $"continues:{Fingerprint(query.Continuation?.PartialAnswer)}",
            // #5408: con i riferimenti a parte il testo non porta segni di pagina; senza, li porta come vuole il profilo.
            $"refs:{(query.ReferencesAttached ? "attached" : "inline")}",
            query.Query);

        return _cache.GenerateQaCacheKey(query.GameId, shape);
    }

    /// <summary>
    /// Lo stile come lo legge <see cref="AnswerPromptBuilder.ResponseStyleInstruction"/>: tutto ciò che
    /// non è «detailed» o «continuation» produce le stesse istruzioni, quindi la stessa chiave.
    /// </summary>
    private static string NormalizedResponseStyle(string? responseStyle) => responseStyle switch
    {
        "detailed" => "detailed",
        "continuation" => "continuation",
        _ => "concise",
    };

    /// <summary>Il filtro per documento in forma canonica: senza filtro, vuoto; gli id ordinati.</summary>
    private static string DocumentFilterOf(IReadOnlyList<Guid>? documentIds) =>
        documentIds is { Count: > 0 }
            ? string.Join(',', documentIds.Distinct().OrderBy(id => id).Select(id => id.ToString("N")))
            : string.Empty;

    /// <summary>
    /// L'impronta di un ingrediente della risposta. Calcolata sul testo com'è: la chiave poi viene
    /// portata in minuscolo, e due cronologie che differiscono per le maiuscole restano distinte.
    /// </summary>
    private static string Fingerprint(string? text) =>
        string.IsNullOrEmpty(text) ? "-" : CryptographyHelper.ComputeSha256Hash(text);

    /// <summary>
    /// #5247: gli eventi di un pezzo già localizzato. Senza raccordo, il pezzo com'è; con il raccordo, prima la riga
    /// incompleta da sostituire, se il modello l'ha riscritta, poi il testo da accodare. A fine stream il raccordo
    /// decide anche su ciò che tratteneva.
    /// </summary>
    private IEnumerable<RagStreamingEvent> Joined(ContinuationJoiner? joiner, string visible, bool streamEnded = false)
    {
        if (joiner is null)
        {
            if (visible.Length > 0)
            {
                yield return CreateEvent(StreamingEventType.Token, new StreamingToken(visible));
            }

            yield break;
        }

        var steps = new List<JoinStep> { joiner.Push(visible) };
        if (streamEnded)
        {
            steps.Add(joiner.Complete());
        }

        foreach (var step in steps)
        {
            if (step.Replace is not null)
            {
                yield return CreateEvent(
                    StreamingEventType.ContinuationReplace, new StreamingContinuationReplace(step.Replace));
            }

            if (step.Text.Length > 0)
            {
                yield return CreateEvent(StreamingEventType.Token, new StreamingToken(step.Text));
            }
        }
    }

    private RagStreamingEvent CreateEvent(StreamingEventType type, object? data)
    {
        return new RagStreamingEvent(type, data, _timeProvider.GetUtcNow().UtcDateTime);
    }
}
