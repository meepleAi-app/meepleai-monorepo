using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.Infrastructure;

/// <summary>
/// Issue #3688 — inventario dei write-path delle entità che dichiarano un concurrency token.
///
/// <para>
/// <b>Perché esiste.</b> Un'entità con token <c>xmin</c> può essere persistita in modo corretto o
/// rotto, e la differenza non si vede né dal modello né dai test: <b>EF InMemory non ha la colonna
/// di sistema <c>xmin</c></b>, quindi entrambi i casi passano. #3670 ha trovato
/// <c>GameToolkitRepository</c> rotto in produzione su ~21 call site — rinominare un toolkit,
/// aggiungere un dice tool, salvare un preset — con l'intera suite verde.
/// </para>
/// <para>
/// <b>Il difetto.</b> <c>MapToPersistence</c> + <c>DbSet.Update(entity)</c> su un'istanza
/// <b>detached</b> il cui token vale 0 emette <c>UPDATE … WHERE xmin = 0</c>. <c>xmin</c> non è mai
/// 0 per una tupla viva, quindi zero righe, <c>DbUpdateConcurrencyException</c>, 500 — su
/// <b>ogni</b> scrittura, non su una race.
/// </para>
/// <para>
/// <b>Le tre tecniche che lo evitano</b>, tutte in uso nel repository e tutte legittime:
/// <list type="bullet">
///   <item><see cref="WritePathTechnique.OriginalValue"/> — <c>entry.Property(e =&gt; e.Xmin)
///   .OriginalValue = aggregate.Xmin</c> prima di salvare (<c>AlertChannelRepository:78</c>).</item>
///   <item><see cref="WritePathTechnique.TokenRoundTrip"/> — il mapper riporta il token letto
///   nell'entità mappata, così <c>Update()</c> su detached parte dal valore giusto
///   (<c>PlayRecordRepository:469</c>, con commento).</item>
///   <item><see cref="WritePathTechnique.TrackedMutation"/> — si carica l'entità tracked e la si
///   muta, così EF conserva l'original value caricato
///   (<c>MechanicGoldenClaimRepository:72</c>).</item>
/// </list>
/// </para>
/// <para>
/// <b>Che cosa protegge questo test.</b> Non prova che un write-path sia corretto — quello si
/// dimostra solo su Postgres, e il modello è
/// <c>GameToolkitRepositoryPostgresConcurrencyTests</c> (#3670). Protegge dall'altra cosa: che una
/// <b>nuova</b> entità con token entri nel modello senza che nessuno abbia deciso, e scritto, come
/// viene persistita. Un test di convenzione sull'inventario costa una riga per entità; un test di
/// concorrenza Postgres per ogni repository sano costerebbe Testcontainers su tutto l'inventario e
/// sarebbe la prima cosa a essere tagliata.
/// </para>
/// <para>
/// <b>Se questo test fallisce</b> hai aggiunto (o rimosso) un concurrency token. Leggi il
/// write-path del repository che scrive quell'entità, stabilisci quale delle tre tecniche usa —
/// se non ne usa nessuna, è rotto e lo scoprirai solo in produzione — e aggiungi la riga qui.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Infrastructure")]
[Trait("Issue", "3688")]
public sealed class ConcurrencyTokenWritePathInventoryTests
{
    internal enum WritePathTechnique
    {
        /// <summary>Il repository assegna esplicitamente <c>OriginalValue</c> al token.</summary>
        OriginalValue,

        /// <summary>Il mapper riporta il token letto nell'entità mappata prima di <c>Update()</c>.</summary>
        TokenRoundTrip,

        /// <summary>Il repository carica l'entità tracked e la muta, senza <c>Update()</c> su detached.</summary>
        TrackedMutation,

        /// <summary>
        /// Nessun codice scrive più l'entità: è ritirata e resta mappata solo finché la consegna
        /// contract non toglie la tabella. Un write-path nuovo deve scegliere una delle tecniche sopra.
        /// </summary>
        NoWritePath,
    }

    /// <summary>
    /// Ogni entità con token <c>xmin</c> (<see cref="uint"/>), con il modo in cui il suo write-path
    /// preserva il token. La chiave è il nome CLR dell'entità.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (WritePathTechnique Technique, string WritePath)> DeclaredWritePaths =
        new Dictionary<string, (WritePathTechnique, string)>(StringComparer.Ordinal)
        {
            ["AlertChannelEntity"] = (WritePathTechnique.OriginalValue, "AlertChannelRepository:78 — il pattern di riferimento"),
            ["EmailChangeRequestEntity"] = (WritePathTechnique.OriginalValue, "EmailChangeRequestRepository.UpdateAsync — carica la riga AsTracking e fissa l'originale di Xmin a quello letto con la richiesta; nessun Update() su detached. Provato su Postgres in EmailChangeConfirmationEndpointTests: conferma e annullamento simultanei, uno vince e l'altro riceve 409 (#5449)"),
            ["GameNightEventEntity"] = (WritePathTechnique.OriginalValue, "GameNightEventRepository"),
            ["GameToolkitEntity"] = (WritePathTechnique.OriginalValue, "GameToolkitRepository (#3670 — qui il difetto è stato trovato)"),
            ["LiveGameSessionEntity"] = (WritePathTechnique.OriginalValue, "LiveSessionRepository (ADR-060)"),
            ["SharedGameEntity"] = (WritePathTechnique.OriginalValue, "SharedGameRepository"),

            ["AbTestSession"] = (WritePathTechnique.TokenRoundTrip, "AbTestSessionRepository:87 — legge AsNoTracking e riattacca con Update(); l'aggregato è l'entità EF e trasporta il token letto (#3651 lotto 5)"),
            ["CertificationThresholdsConfigEntity"] = (WritePathTechnique.TokenRoundTrip, "CertificationThresholdsConfigRepository:87 — Xmin = config.XminVersion"),
            ["GameBook"] = (WritePathTechnique.TokenRoundTrip, "GameBookRepository:58 — l'aggregato è l'entità EF e trasporta il token letto"),
            ["GameNightInvitationEntity"] = (WritePathTechnique.TokenRoundTrip, "GameNightInvitationRepository.MapToPersistence — Xmin = domain.Xmin, poi Update() su detached; i tre marcatori «scritto a» sono ExecuteUpdate mirati e non passano dal token. Provato su Postgres in GameNightInvitationXminConcurrencyTests e GameNightInvitationHandlerConcurrencyTests (#4744)"),
            ["GameNightPlaylistEntity"] = (WritePathTechnique.TokenRoundTrip, "GameNightPlaylistRepository:180 (#2306)"),
            ["MechanicAnalysisEntity"] = (WritePathTechnique.TokenRoundTrip, "MechanicAnalysisRepository:391, con Xmin escluso da IsModified"),
            ["MechanicCardEntity"] = (WritePathTechnique.TokenRoundTrip, "MechanicCardRepository:159"),
            ["PdfDocumentEntity"] = (WritePathTechnique.TokenRoundTrip, "PdfDocumentRepository:338 (#3694) — il commento a :333 spiega il difetto"),
            ["PhotoBatchUpload"] = (WritePathTechnique.TokenRoundTrip, "PhotoBatchUploadRepository:75 — legge AsNoTracking e riattacca con Update(); l'aggregato è l'entità EF e trasporta il token (#3651 lotto 8)"),
            ["PlayRecordEntity"] = (WritePathTechnique.TokenRoundTrip, "PlayRecordRepository:469 — «round-trip for detached Update (ADR-060)»"),
            ["ProposalMigrationEntity"] = (WritePathTechnique.TokenRoundTrip, "ProposalMigrationRepository:117 — Xmin nel mapper; UpdateAsync ha un ramo detached a :97 (#3651 lotto 7)"),
            ["GameSessionStateEntity"] = (WritePathTechnique.TokenRoundTrip, "GameSessionStateRepository.UpdateAsync — detach del tracked, radice Modified con il token nel mapper, snapshot riconciliati Added/Unchanged (#3651 lotto 10, #5254)"),
            ["SessionEntity"] = (WritePathTechnique.TokenRoundTrip, "SessionMapper:37/:74 — il round-trip esisteva già, cambia solo il tipo del token (#3651 lotto 10)"),
            ["RuleSpecEntity"] = (WritePathTechnique.TrackedMutation, "UpdateRuleSpecCommandHandler — nuove versioni sono INSERT; gli update passano da entità tracciata. Il token esce come ETag (#2055 → #3651)"),
            ["ShareRequestEntity"] = (WritePathTechnique.TokenRoundTrip, "ShareRequestRepository:259 (#3698)"),
            ["SharedGameTranslationEntity"] = (WritePathTechnique.TokenRoundTrip, "SharedGameTranslationRepository:54-58 — Attach + Modified con il token nell'entità"),
            ["UserLibraryEntryEntity"] = (WritePathTechnique.TokenRoundTrip, "UserLibraryRepository:600 — Xmin = domainEntity.Xmin nel mapper; UpdateAsync persiste un grafo detached (#3651 lotto 6)"),
            ["ToolkitVersionEntity"] = (WritePathTechnique.TokenRoundTrip, "ToolkitVersionRepository:173 (#3688 → #3704)"),

            ["AgentProfile"] = (WritePathTechnique.TrackedMutation, "AgentProfileRepository.GetAsync — AsTracking esplicito; l'aggregato si muta e si salva con la UoW, mai Update() su detached. Provato su Postgres in AgentProfilePersistenceIntegrationTests (#4167)"),
            ["AssistantProposal"] = (WritePathTechnique.TrackedMutation, "AssistantProposalRepository.GetAsync / ListOpenBySessionAsync — AsTracking esplicito; l'aggregato si muta e si salva con la UoW, mai Update() su detached. Provato su Postgres in AssistantProposalRepositoryIntegrationTests (#4275). ExpirePendingBySessionAsync (#4276) è una seconda scrittura, d'insieme e senza token di proposito: porta a Expired solo le righe ancora Pending, e chi stava prenotando la stessa proposta perde sul token"),
            ["BggTosHashEntity"] = (WritePathTechnique.TrackedMutation, "BggTosWatcherJob:129-169 — riga singleton caricata AsTracking e mutata (#3651 lotto 4)"),
            ["DomainEventOutboxEntity"] = (WritePathTechnique.TrackedMutation, "DomainEventOutboxProcessor:118 — righe tracked mutate via MarkSent/MarkRetry/MarkFailed (#1535)"),
            ["CatalogSeedDraftEntity"] = (WritePathTechnique.TrackedMutation, "CatalogSeedDraftRepository — le letture dei percorsi di scrittura usano AsTracking (PERF-06), #3651 lotto 5"),
            ["GameCoverAssignmentEntity"] = (WritePathTechnique.TrackedMutation, "SharedGameRepository:244 — riconciliazione su set AsTracking"),
            ["KbQualityBudgetCounter"] = (WritePathTechnique.TrackedMutation, "EvaluationRepository:171 — counter caricato tracked e mutato, con retry loop su DbUpdateConcurrencyException (#3651 lotto 9)"),
            ["MechanicGoldenClaimEntity"] = (WritePathTechnique.TrackedMutation, "MechanicGoldenClaimRepository:72 — il commento descrive per esteso il difetto evitato"),
            ["ProviderCredential"] = (WritePathTechnique.TrackedMutation, "ProviderCredentialRepository (#3683)"),
        };

    /// <summary>
    /// Entità il cui concurrency token è ancora <c>byte[]</c> su una colonna <c>bytea</c> — #3651.
    ///
    /// <para>
    /// Su queste il token è dichiarato ma <b>inerte</b>: Postgres non popola una <c>bytea</c>, il
    /// valore resta <c>null</c> e non cambia mai fra un update e l'altro, quindi nessun conflitto
    /// viene mai rilevato (last-write-wins silenzioso). Non hanno un write-path da classificare
    /// perché non c'è nulla da preservare: la loro voce è un debito, non una tecnica.
    /// </para>
    /// <para>
    /// Quando #3651 converte una di queste a <c>uint Xmin</c>, questo test costringe a spostarne la
    /// riga in <see cref="DeclaredWritePaths"/> — cioè a stabilire come il write-path preserva il
    /// token appena acceso. È il punto in cui i due difetti si toccano: convertire senza guardare
    /// il write-path sposta dal guasto di #3651 a quello di #3688.
    /// </para>
    /// </summary>
    /// <remarks>
    /// <b>Vuota dal 2026-08-17</b>: #3651 ha convertito tutte e undici le entità. Il test resta
    /// perché il suo valore non è la lista ma il divieto — una nuova entità con token <c>byte[]</c>
    /// fallisce <see cref="EveryByteaTokenIsAccountedForAsPendingConversion"/> invece di entrare
    /// nel modello con una protezione inerte, che è il modo in cui questo difetto si è propagato
    /// per copia undici volte.
    /// </remarks>
    private static readonly IReadOnlySet<string> PendingByteaConversions =
        new HashSet<string>(StringComparer.Ordinal)
        {
        };

    /// <summary>
    /// Entità il cui concurrency token è una <b>colonna normale</b> usata come guardia di stato, non
    /// <c>xmin</c> né <c>bytea</c> (#4581). La chiave è il nome CLR dell'entità; il valore è la
    /// proprietà che porta il token e il perché.
    ///
    /// <para>
    /// Una guardia di stato non protegge da ogni scrittura concorrente, come fa <c>xmin</c>: rende
    /// condizionale l'UPDATE a un valore preciso della colonna. Per questo non rientra in
    /// <see cref="DeclaredWritePaths"/> e va dichiarata qui, con il write-path che fissa l'originale.
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (string Property, string Reason)> DeclaredStateTokens =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["ShareLinkEntity"] = ("RevokedAt", "ShareLinkRepository.UpdateAsync fissa l'originale a NULL: una scrittura del proprietario vale solo su un link non revocato, quindi nessuna scrittura annulla una revoca. La visita non passa dall'aggregato (TryRecordAccessAsync) e UpdateAsync non scrive i contatori. Niente xmin di proposito, come per LibraryShareLinkEntity: ogni visita lo cambierebbe e farebbe fallire la revoca di un link molto visitato (#4573)"),
            ["LibraryShareLinkEntity"] = ("RevokedAt", "LibraryShareLinkRepository.UpdateAsync fissa l'originale a NULL: una scrittura del proprietario vale solo su un link non revocato, quindi nessuna scrittura annulla una revoca. Le visite non passano dall'aggregato (TryRecordAccessAsync). Niente xmin di proposito: ogni visita lo cambierebbe e farebbe fallire con 409 la revoca di un link molto visitato (#4558)"),
        };

    private static MeepleAiDbContext CreateModelOnlyContext()
    {
        // Nessuna connessione viene aperta: costruire il modello non tocca il database. Il provider
        // è Npgsql (non InMemory) di proposito — è il provider che mappa `xmin` a un concurrency
        // token, ed è esattamente la configurazione che questo inventario deve osservare.
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=model_only;Username=none;Password=none",
                o => o.UseVector()) // #3547: richiesto dal modello
            .Options;

        return new MeepleAiDbContext(options, Mock.Of<IMediator>(), Mock.Of<IDomainEventCollector>());
    }

    private static IReadOnlyList<(string EntityName, Type TokenType, string PropertyName)> DiscoverConcurrencyTokens()
    {
        using var context = CreateModelOnlyContext();

        return context.Model.GetEntityTypes()
            .Select(entityType => new
            {
                Name = entityType.ClrType.Name,
                Token = entityType.GetProperties().FirstOrDefault(p => p.IsConcurrencyToken),
            })
            .Where(x => x.Token is not null)
            .Select(x => (x.Name, TokenType: x.Token!.ClrType, PropertyName: x.Token!.Name))
            .DistinctBy(x => x.Name, StringComparer.Ordinal)
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsXminOrBytea(Type tokenType) => tokenType == typeof(uint) || tokenType == typeof(byte[]);

    private static bool IsDeclaredStateToken(string entityName, string propertyName) =>
        DeclaredStateTokens.TryGetValue(entityName, out var declared)
        && string.Equals(declared.Property, propertyName, StringComparison.Ordinal);

    [Fact]
    public void EveryXminTokenDeclaresHowItsWritePathPreservesIt()
    {
        var undeclared = DiscoverConcurrencyTokens()
            .Where(x => x.TokenType == typeof(uint))
            .Select(x => x.EntityName)
            .Where(name => !DeclaredWritePaths.ContainsKey(name))
            .ToList();

        undeclared.Should().BeEmpty(
            "ogni entità con token xmin deve dichiarare come il suo write-path lo preserva "
            + "(#3688): OriginalValue, TokenRoundTrip o TrackedMutation. Non dichiarate: {0}. "
            + "Leggi il repository che scrive l'entità: se fa MapToPersistence + Update() su "
            + "detached senza riportare il token, OGNI scrittura fallirà su Postgres e la suite "
            + "resterà verde, perché InMemory non ha la colonna di sistema xmin.",
            string.Join(", ", undeclared));
    }

    [Fact]
    public void EveryByteaTokenIsAccountedForAsPendingConversion()
    {
        var unaccounted = DiscoverConcurrencyTokens()
            .Where(x => x.TokenType == typeof(byte[]))
            .Select(x => x.EntityName)
            .Where(name => !PendingByteaConversions.Contains(name))
            .ToList();

        unaccounted.Should().BeEmpty(
            "un concurrency token byte[] su colonna bytea non protegge nulla — Postgres non la "
            + "popola mai (#3651). Una nuova entità non può nascere così: usa uint Xmin sulla "
            + "colonna di sistema, come le altre. Non contabilizzate: {0}",
            string.Join(", ", unaccounted));
    }

    [Fact]
    public void TheInventoryDoesNotOutliveTheModel()
    {
        var discovered = DiscoverConcurrencyTokens();
        var xminEntities = discovered.Where(x => x.TokenType == typeof(uint)).Select(x => x.EntityName).ToHashSet(StringComparer.Ordinal);
        var byteaEntities = discovered.Where(x => x.TokenType == typeof(byte[])).Select(x => x.EntityName).ToHashSet(StringComparer.Ordinal);

        var staleWritePaths = DeclaredWritePaths.Keys.Where(name => !xminEntities.Contains(name)).ToList();
        var stalePending = PendingByteaConversions.Where(name => !byteaEntities.Contains(name)).ToList();

        staleWritePaths.Should().BeEmpty(
            "una voce di DeclaredWritePaths che non corrisponde più a un'entità con token xmin è "
            + "rumore: o il token è stato rimosso (togli la riga), o l'entità è stata rinominata "
            + "(aggiorna la riga). Voci stale: {0}",
            string.Join(", ", staleWritePaths));

        stalePending.Should().BeEmpty(
            "una voce di PendingByteaConversions che non ha più un token bytea è stata convertita "
            + "da #3651: spostala in DeclaredWritePaths dichiarando come il write-path preserva il "
            + "token appena acceso — è il passaggio in cui il guasto di #3651 può diventare quello "
            + "di #3688. Voci stale: {0}",
            string.Join(", ", stalePending));
    }

    [Fact]
    public void NoConcurrencyTokenUsesAnUnexpectedClrType()
    {
        var unexpected = DiscoverConcurrencyTokens()
            .Where(x => !IsXminOrBytea(x.TokenType) && !IsDeclaredStateToken(x.EntityName, x.PropertyName))
            .Select(x => $"{x.EntityName}.{x.PropertyName} ({x.TokenType.Name})")
            .ToList();

        unexpected.Should().BeEmpty(
            "questo inventario conosce tre forme di token: uint (xmin, quella corretta), byte[] "
            + "(bytea, inerte, in via di conversione da #3651) e le guardie di stato dichiarate in "
            + "DeclaredStateTokens (#4581). Un token che non è nessuna delle tre non sarebbe "
            + "classificato da nessun test e passerebbe inosservato: se è una guardia di stato voluta, "
            + "dichiarala con la proprietà e il write-path che ne fissa l'originale. Non classificati: {0}",
            string.Join(", ", unexpected));
    }

    [Fact]
    public void EveryDeclaredStateTokenStillExistsInTheModel()
    {
        var discovered = DiscoverConcurrencyTokens()
            .Where(x => !IsXminOrBytea(x.TokenType))
            .Select(x => $"{x.EntityName}.{x.PropertyName}")
            .ToHashSet(StringComparer.Ordinal);

        var stale = DeclaredStateTokens
            .Select(x => $"{x.Key}.{x.Value.Property}")
            .Where(declared => !discovered.Contains(declared))
            .ToList();

        stale.Should().BeEmpty(
            "una voce di DeclaredStateTokens che non corrisponde più a un token di stato nel modello è "
            + "rumore: o il token è stato tolto o cambiato (togli o aggiorna la riga), o l'entità è stata "
            + "rinominata. Voci stale: {0}",
            string.Join(", ", stale));
    }
}
