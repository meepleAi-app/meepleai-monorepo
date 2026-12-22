using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Moq;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5515: ogni colonna che tiene l'id di un utente ha una chiave esterna verso <c>users</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="UserForeignKeyDeleteBehaviorArchitectureTests"/> (#5369) legge le chiavi esterne del modello: una colonna con
/// l'id di un utente ma senza chiave gli sfugge. Dopo la cancellazione dell'account quella colonna resta con l'id di un
/// utente che non c'è più, e nessuno se ne accorge: il dato dell'utente non se ne va, e la traccia degli altri non diventa
/// anonima. Questo test trova quelle colonne dal nome, perché lo schema non ha altro da dire: tipo <see cref="Guid"/>, un
/// nome da riferimento a un utente (<see cref="UserReferenceColumns.LooksLikeAUserReference"/>), nessuna chiave esterna.
/// </para>
/// <para>
/// Una colonna con una chiave esterna verso un'altra tabella non è un riferimento a un utente e non conta. Una colonna dal
/// nome sbagliato, che tiene l'id di un utente senza averne l'aspetto, sfugge anche a questo test: il nome è l'unico
/// indizio che il modello offre.
/// </para>
/// <para>
/// Una voce nuova in <see cref="Exempt"/> va motivata riga per riga. <see cref="AwaitingTreatment"/> è il censimento di
/// #5515 non ancora trattato: si svuota man mano che le colonne ricevono la loro chiave o la loro pulizia, e una voce non
/// ci si aggiunge.
/// </para>
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5515")]
public sealed class UserReferenceColumnForeignKeyArchitectureTests
{
    /// <summary>
    /// Colonne dal nome di un riferimento a un utente che non lo sono, o che restano senza chiave per una ragione scritta
    /// qui, riga per riga.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Exempt =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["agent_game_state_snapshots.active_player_id"] =
                "non è un utente: il giocatore di turno nello stato di gioco di un agente, letto solo come testo " +
                "(GameStateSource); nessuno la scrive in produzione",
            ["game_night_sessions.winner_id"] =
                "non è un utente: è l'id del partecipante della sessione di tracking, che " +
                "CompleteGameNightSessionCommandHandler cerca fra session.Participants",
            ["kb_quality_budget_counters.TenantId"] =
                "nessuno la scrive dal #4166; teneva l'id dell'utente o Guid.Empty, e KbQualityCostCapResetJob cancella " +
                "i mesi passati: le righe se ne vanno da sole",
            ["session_attachments.player_id"] =
                "non è un utente: è il posto al tavolo (LiveSessionPlayer.Id) che UploadSessionAttachmentCommandHandler " +
                "valida; l'utente si raggiunge da live_session_players.user_id, che la chiave ce l'ha",
        };

    /// <summary>
    /// #5515: il censimento delle colonne ancora senza chiave, con il trattamento proposto. Si svuota: una colonna trattata
    /// esce da qui, e il test che segue fallisce finché resta.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AwaitingTreatment =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // ---- Dell'utente: se ne va con lui ----
            ["agent_feedback.UserId"] = "CASCADE: il feedback dell'utente su un messaggio (ProvideAgentFeedbackCommandHandler)",
            ["analysis_feedback.UserId"] = "CASCADE: sarebbe il feedback dell'utente; la tabella non ha scrittori",
            ["custom_rag_pipelines.created_by"] =
                "CASCADE: la pipeline privata dell'utente (SaveCustomPipelineCommandHandler); l'accesso passa da qui",
            ["email_queue_items.user_id"] =
                "CASCADE: le mail in coda per l'utente; una pending partirebbe verso un account cancellato",
            ["game_books.owner_user_id"] =
                "CASCADE: il libro personale; SET NULL lo pubblicherebbe, perché NULL vuol dire libro comunitario",
            ["game_memories.owner_id"] = "CASCADE: regole della casa, note e glossario dell'utente (AgentMemory)",
            ["game_night_playlists.creator_user_id"] =
                "CASCADE: la playlist dell'utente; ogni comando controlla che sia sua",
            ["game_night_rsvps.user_id"] = "CASCADE: la risposta dell'utente a una serata; la serata resta",
            ["game_night_votes.voter_user_id"] = "CASCADE: il voto dell'utente; il conteggio della serata cambia",
            ["game_reviews.UserId"] = "CASCADE: la recensione dell'utente; oggi nessun endpoint la scrive",
            ["gamebook_campaign_sessions.created_by"] = "CASCADE: sempre uguale a owner_user_id",
            ["gamebook_campaign_sessions.owner_user_id"] =
                "CASCADE: la campagna dell'utente (CreateGamebookCampaignHandler); ogni comando controlla il proprietario",
            ["gamebook_campaign_sessions.updated_by"] = "CASCADE: sempre il proprietario, la riga è sua",
            ["gamebook_glossary_entries.created_by"] = "CASCADE: il glossario della campagna dell'utente",
            ["gamebook_glossary_entries.updated_by"] = "CASCADE: sempre il proprietario della campagna",
            ["insight_feedback.user_id"] = "CASCADE: il feedback dell'utente (SubmitInsightFeedbackCommandHandler)",
            ["kb_user_feedback.user_id"] = "CASCADE: il feedback dell'utente su una KB (SubmitKbFeedbackCommandHandler)",
            ["mechanic_card_feedback.user_id"] =
                "CASCADE: il voto dell'utente su una card; conta per l'auto-soppressione, che al giro dopo si ricalcola",
            ["notification_preferences.UserId"] = "CASCADE: preferenze e chiavi push dell'utente",
            ["notification_queue_items.recipient_user_id"] = "CASCADE: le notifiche in coda per l'utente",
            ["notifications.user_id"] = "CASCADE: le notifiche dell'utente",
            ["ProposalMigrations.UserId"] =
                "CASCADE: la scelta dell'utente sul suo gioco privato (CreateProposalMigrationOnApprovalHandler)",
            ["SessionNotes.ParticipantId"] =
                "CASCADE: la nota privata dell'utente; nonostante il nome, l'endpoint ci scrive l'id dell'utente",
            ["slack_connections.user_id"] =
                "CASCADE: il collegamento Slack dell'utente, con il token del bot, che oggi resta nel database",
            ["toolkits.owner_user_id"] = "CASCADE: l'override personale del toolkit; oggi nessuno lo scrive",
            ["translated_paragraphs.created_by"] =
                "CASCADE: la traduzione della campagna dell'utente (TranslateGamebookSegmentQueryHandler)",
            ["user_ai_consents.UserId"] = "CASCADE: il consenso AI dell'utente",
            ["user_badges.user_id"] = "CASCADE: i badge dell'utente",

            // ---- Restano agli altri, con l'autore a NULL ----
            ["assistant_proposals.resolved_by"] = "SET NULL: l'host che ha risolto la proposta; la partita resta",
            ["game_books.created_by"] =
                "SET NULL, diventa nullable: il libro comunitario resta (quello personale va con owner_user_id); il " +
                "seeder può scrivere Guid.Empty, da pulire nella migrazione",
            ["game_books.updated_by"] = "SET NULL: segue game_books.created_by",
            ["game_night_events.organizer_id"] =
                "SET NULL, diventa nullable: la serata resta ai partecipanti come le sue foto (decisione del " +
                "2026-12-21); le azioni riservate all'organizzatore vanno riviste",
            ["game_night_invitations.created_by"] = "SET NULL, diventa nullable: l'organizzatore che ha invitato",
            ["game_night_photos.UploadedByUserId"] =
                "SET NULL, diventa nullable: decisione dell'utente del 2026-12-21, la foto e il file restano",
            ["group_memories.creator_id"] =
                "SET NULL, diventa nullable: il gruppo resta ai membri; la lettura passa da GroupMemory.Create, che " +
                "rifiuta un creatore vuoto",
            ["kb_reindex_jobs.UserId"] =
                "SET NULL, diventa nullable: chi ha chiesto la reindicizzazione; lo stato lo vede solo lui",
            ["live_session_diary_entries.author_id"] =
                "SET NULL, diventa nullable: il diario della partita resta; il mapper rifà DiaryEntry, che rifiuta un " +
                "autore vuoto",
            ["pause_snapshots.saved_by_user_id"] =
                "SET NULL, diventa nullable: l'host che ha messo in pausa; la costante 0000…0001 dei salvataggi " +
                "automatici diventa NULL (IsAutoSave c'è già), anche nella migrazione",
            ["play_record_photos.UploadedByUserId"] =
                "SET NULL, diventa nullable: decisione dell'utente del 2026-12-21; i DTO hanno un Guid non nullable",
            ["play_record_versions.CreatedByUserId"] = "SET NULL, diventa nullable: la versione della partita resta",
            ["session_checkpoints.CreatedBy"] = "SET NULL: il checkpoint della sessione resta",
            ["session_events.CreatedBy"] = "SET NULL: il diario della sessione; NULL è già l'evento di sistema",
            ["session_invites.created_by_user_id"] = "SET NULL, diventa nullable: l'host; nessuno legge la colonna",
            ["session_snapshots.created_by_player_id"] =
                "SET NULL: nonostante il nome è l'id dell'utente che ha creato lo snapshot",
            ["session_tracking_score_entries.created_by"] = "SET NULL, diventa nullable: chi ha scritto il punteggio",
            ["session_tracking_sessions.created_by"] =
                "SET NULL, diventa nullable: la sessione resta ai partecipanti, user_id è già SET NULL",
            ["session_tracking_sessions.updated_by"] = "SET NULL: l'ultimo che ha scritto un punteggio",
            ["share_requests.created_by"] = "SET NULL, diventa nullable: sempre uguale a share_requests.user_id",
            ["share_requests.modified_by"] = "SET NULL: l'admin o il richiedente che ha toccato la richiesta",
            ["ToolkitVersions.PublishedBy"] =
                "SET NULL, diventa nullable: la versione pubblicata resta a chi l'ha installata",
            ["ToolkitVersions.YankedBy"] = "SET NULL: segue ToolkitVersions.PublishedBy",
            ["vision_snapshots.user_id"] =
                "SET NULL, diventa nullable: la foto della partita resta, per analogia con la decisione sulle foto",
            ["whiteboard_states.last_modified_by"] = "SET NULL, diventa nullable: la lavagna della sessione resta",

            // ---- Tracce admin, anonime ----
            ["ab_test_variants.evaluator_id"] = "SET NULL, diventa nullable: l'admin che ha valutato (tipo owned)",
            ["admin_rag_strategies.created_by"] = "SET NULL, diventa nullable: configurazione admin",
            ["audit_logs.impersonated_user_id"] =
                "SET NULL: nonostante il nome è l'admin che agisce durante un'impersonazione (AuditLoggingBehavior)",
            ["batch_jobs.CreatedBy"] = "SET NULL, diventa nullable: l'admin che ha lanciato il job",
            ["BggImportQueue.RequestedByUserId"] = "SET NULL: l'admin che ha messo in coda l'import",
            ["catalog_seed_drafts.approved_by_user_id"] = "SET NULL: l'admin che ha approvato",
            ["catalog_seed_drafts.created_by_user_id"] = "SET NULL, diventa nullable: l'admin che ha accodato",
            ["certification_thresholds_config.updated_by_user_id"] = "SET NULL: configurazione admin, riga unica",
            ["document_evaluation_runs.TriggeredByAdminId"] =
                "SET NULL, diventa nullable: chi ha avviato la valutazione (l'impersonato, durante un'impersonazione)",
            ["email_templates.last_modified_by"] = "SET NULL: l'admin che ha modificato il modello",
            ["game_categories.updated_by"] = "SET NULL: l'admin che ha modificato la categoria",
            ["game_cover_assignments.created_by"] = "SET NULL, diventa nullable: admin o editor; la copertina resta",
            ["game_cover_assignments.updated_by"] = "SET NULL: admin o editor",
            ["game_state_templates.created_by"] = "SET NULL, diventa nullable: admin o editor; il template resta",
            ["GameToolkits.ReviewedByUserId"] = "SET NULL: l'admin che ha revisionato",
            ["ledger_entries.CreatedByUserId"] = "SET NULL: l'admin della voce manuale; le automatiche sono già NULL",
            ["LlmSystemConfigs.UpdatedByUserId"] = "SET NULL: configurazione admin",
            ["mechanic_analyses.certified_by_user_id"] = "SET NULL: l'admin che ha forzato la certificazione",
            ["mechanic_analyses.cost_cap_override_by"] = "SET NULL: l'admin che ha superato il tetto di spesa",
            ["mechanic_analyses.created_by"] =
                "SET NULL, diventa nullable: l'admin che ha avviato l'estrazione; le transizioni automatiche lo usano " +
                "come attore e rifiutano Guid.Empty, quindi serve un attore di sistema",
            ["mechanic_analyses.reviewed_by"] = "SET NULL: l'admin revisore, o il creatore nelle chiusure automatiche",
            ["mechanic_analyses.suppressed_by"] = "SET NULL: l'admin del takedown",
            ["mechanic_card_audit_log.actor_id"] =
                "SET NULL, diventa nullable: l'admin che pubblica; la costante 0000…0001 dell'auto-soppressione " +
                "diventa NULL, anche nella migrazione",
            ["mechanic_cards.published_by"] = "SET NULL, diventa nullable: l'admin che ha pubblicato la card",
            ["mechanic_cards.suppressed_by"] =
                "SET NULL: oggi contiene solo la costante 0000…0001 dell'auto-soppressione, che diventa NULL",
            ["mechanic_claims.reviewed_by"] = "SET NULL: l'admin revisore",
            ["mechanic_golden_claims.curator_user_id"] =
                "SET NULL, diventa nullable: l'admin curatore; il seeder può scrivere Guid.Empty",
            ["mechanic_status_audit.actor_id"] = "SET NULL, diventa nullable: traccia admin",
            ["mechanic_suppression_audit.actor_id"] = "SET NULL, diventa nullable: traccia admin del takedown",
            ["model_change_logs.ChangedByUserId"] = "SET NULL: oggi tutti i chiamanti scrivono NULL",
            ["pdf_documents.copyright_disclaimer_accepted_by"] =
                "SET NULL: lo stato si legge da copyright_disclaimer_accepted_at; si perde solo chi l'ha accettato",
            ["pdf_documents.updated_by"] = "SET NULL: proprietario o staff che ha modificato i metadati",
            ["playground_test_scenarios.created_by"] = "SET NULL, diventa nullable: configurazione admin condivisa",
            ["processing_queue_config.updated_by"] = "SET NULL: configurazione admin, riga unica",
            ["prompt_versions.ActivatedByUserId"] =
                "SET NULL: l'admin che ha attivato la versione; prompt_audit_logs è già SET NULL",
            ["provider_credentials.rotated_by_user_id"] =
                "SET NULL, diventa nullable: la riga è la chiave attiva del provider, una CASCADE la cancellerebbe",
            ["provider_probe_audit_entries.actor_id"] = "SET NULL, diventa nullable: traccia admin",
            ["rag_executions.executed_by_user_id"] = "SET NULL, diventa nullable: l'admin che ha lanciato il replay",
            ["rulebook_analyses.created_by"] = "SET NULL, diventa nullable: admin o editor; l'analisi resta al catalogo",
            ["share_requests.reviewing_admin_id"] =
                "SET NULL: ExpireLock, ReleaseReview e Approve leggono _reviewingAdminId!.Value, e con NULL una " +
                "richiesta in revisione resterebbe bloccata; vanno rivisti prima",
            ["shared_game_delete_requests.requested_by"] = "SET NULL, diventa nullable: l'editor che ha chiesto",
            ["shared_game_delete_requests.reviewed_by"] = "SET NULL: l'admin che ha deciso",
            ["shared_game_documents.approved_by"] = "SET NULL: oggi resta NULL, perché Approve non viene salvato",
            ["shared_game_documents.created_by"] = "SET NULL, diventa nullable: admin o editor; l'associazione resta",
            ["shared_game_translations.created_by"] = "SET NULL: l'admin della traduzione",
            ["shared_game_translations.deleted_by"] = "SET NULL: l'admin che l'ha cancellata",
            ["shared_game_translations.updated_by"] = "SET NULL: l'admin che l'ha modificata",
            ["shared_games.created_by"] =
                "SET NULL, diventa nullable: admin, editor o l'utente che ha proposto il gioco; il seeder può " +
                "scrivere Guid.Empty",
            ["shared_games.manual_cover_attested_by"] = "SET NULL: l'admin che ha attestato la licenza della copertina",
            ["shared_games.modified_by"] = "SET NULL: admin o editor",
            ["staging_allowlist.added_by_user_id"] = "SET NULL: l'admin che ha aggiunto la voce",
            ["staging_allowlist.deleted_by_user_id"] = "SET NULL: l'admin che l'ha tolta",
            ["users.InvitedByUserId"] =
                "SET NULL: ActivateFromInvitation legge InvitedByUserId!.Value, e con NULL un invitato ancora in " +
                "attesa non potrebbe attivare l'account; va rivisto prima",
            ["wikidata_cover_enrichment_attempts.acknowledged_by"] = "SET NULL: l'admin che ha preso atto",
            ["wikidata_cover_enrichment_attempts.triggered_by_admin_user_id"] = "SET NULL: l'admin, o NULL dallo scheduler",

            // ---- Riga per riga: ciò che è dell'utente si toglie nel comando, il resto passa a SET NULL ----
            ["entity_links.owner_user_id"] =
                "pulizia nel comando dei link Scope.User, che sono dell'utente, dopo i PDF che la leggono; poi SET " +
                "NULL, diventa nullable, per i link Scope.Shared creati da un admin",
            ["GameToolkits.CreatedByUserId"] =
                "pulizia nel comando dei toolkit non pubblicati, che sono dell'utente; poi SET NULL, diventa nullable, " +
                "per i pubblicati, che altri hanno installato",
            ["share_requests.user_id"] =
                "pulizia nel comando delle richieste non approvate, che sono dell'utente; poi SET NULL, diventa " +
                "nullable, per le approvate, provenienza del catalogo",

            // ---- Pulizia nel comando, senza chiave ----
            ["llm_request_logs.user_id"] =
                "pulizia nel comando: DeleteUserLlmData va chiamato anche dal pannello admin; poi passa fra le " +
                "eccezioni, perché la pseudonimizzazione ci scrive un hash che non è un utente",

            // ---- Da decidere: la regola per categoria non basta ----
            ["ab_test_sessions.created_by"] =
                "DA DECIDERE: spazio privato dell'admin (l'elenco filtra per autore) o traccia admin; CASCADE o SET NULL",
            ["ai_request_logs.UserId"] =
                "DA DECIDERE: log con domanda, IP e user agent; SET NULL non lo rende anonimo. CASCADE, oppure SET " +
                "NULL e pulizia di quei campi nel comando",
            ["audit_logs.UserId"] =
                "DA DECIDERE: la riga GdprAccountDeleted la scrive l'outbox dopo la cancellazione, con l'id " +
                "dell'utente cancellato, e una chiave la farebbe fallire",
            ["contributors.user_id"] =
                "DA DECIDERE: il credito dell'utente su un gioco del catalogo; CASCADE toglie il credito, SET NULL " +
                "lo lascia anonimo",
            ["cost_scenarios.CreatedByUserId"] =
                "DA DECIDERE: scenari privati dell'admin (l'elenco filtra per autore); CASCADE o SET NULL",
            ["domain_event_logs.UserId"] =
                "DA DECIDERE: log tecnico e feed attività dell'utente; PayloadJson tiene l'id anche con la colonna a " +
                "NULL. CASCADE, oppure SET NULL e pulizia del payload",
            ["game_analytics_events.user_id"] =
                "DA DECIDERE: l'id arriva dal corpo della richiesta, non dalla sessione; una chiave trasforma un id " +
                "inventato in un 500. Prima l'id dalla sessione, poi SET NULL",
            ["game_night_invitations.responded_by_user_id"] =
                "DA DECIDERE: NULL vuol dire ospite senza account, e SET NULL farebbe ricomparire l'utente come " +
                "ospite con nome ed email. CASCADE, oppure pulizia nel comando",
            ["pdf_documents.ContributorId"] =
                "DA DECIDERE: è l'id dell'utente e insieme il marcatore di un contributo approvato (PdfVisibility, " +
                "DeleteDepartingUserPdfs); SET NULL toglie il marcatore",
            ["rag_pipeline_strategies.created_by_user_id"] =
                "DA DECIDERE: le strategie non template le vede solo l'autore, i template sono condivisi; pulizia " +
                "nel comando più SET NULL, oppure CASCADE",
            ["resource_forecasts.CreatedByUserId"] =
                "DA DECIDERE: previsioni private dell'admin (l'elenco filtra per autore); CASCADE o SET NULL",
            ["security_audit_logs.ActorUserId"] =
                "DA DECIDERE: login, 2FA e azioni admin, con IP e user agent; Metadata può tenere altri id. SET NULL, " +
                "CASCADE per gli eventi propri, o pulizia nel comando",
            ["security_audit_logs.TargetUserId"] = "DA DECIDERE: come security_audit_logs.ActorUserId",
            ["user_sessions.impersonated_by_user_id"] =
                "DA DECIDERE: una sessione viva; SET NULL la trasformerebbe in una sessione normale dell'impersonato. " +
                "CASCADE, oppure revoca nel comando",
        };

    [Fact]
    public void EveryColumnThatHoldsAUserIdHasAForeignKeyToUsers()
    {
        using var context = CreateModelOnlyContext();

        var columns = UserReferenceColumns
            .FindWithoutForeignKey(context.GetService<IDesignTimeModel>().Model, typeof(UserEntity))
            .Where(c => !Exempt.ContainsKey(c.Key) && !AwaitingTreatment.ContainsKey(c.Key))
            .Select(c => c.Describe())
            .ToList();

        string.Join(Environment.NewLine, columns).Should().BeEmpty(
            "a column that holds the id of a user needs a foreign key to users, CASCADE when the row is the user's and " +
            "SET NULL when it stays with the others or is an admin trail: without one, deleting the account leaves the id " +
            "of a user who no longer exists");
    }

    [Fact]
    public void EveryListedColumnIsOneTheDetectorStillReports()
    {
        using var context = CreateModelOnlyContext();
        var reported = UserReferenceColumns
            .FindWithoutForeignKey(context.GetService<IDesignTimeModel>().Model, typeof(UserEntity))
            .Select(c => c.Key)
            .ToHashSet(StringComparer.Ordinal);

        Exempt.Keys.Concat(AwaitingTreatment.Keys).Where(key => !reported.Contains(key)).Should().BeEmpty(
            "a column that got its foreign key, or was renamed, leaves the list: a stale entry would hide the next " +
            "column with that name");
    }

    [Fact]
    public void NoColumnIsBothExemptAndAwaitingTreatment()
    {
        Exempt.Keys.Intersect(AwaitingTreatment.Keys, StringComparer.Ordinal).Should().BeEmpty(
            "a column is either not to be treated, or still to be treated");
    }

    // ---- Il rilevatore, nei due versi ----

    [Theory]
    [InlineData("user_id")]
    [InlineData("UserId")]
    [InlineData("owner_user_id")]
    [InlineData("created_by_user_id")]
    [InlineData("created_by")]
    [InlineData("UpdatedBy")]
    [InlineData("last_modified_by")]
    [InlineData("created_by_id")]
    [InlineData("owner_id")]
    [InlineData("reviewing_admin_id")]
    [InlineData("TriggeredByAdminId")]
    [InlineData("author_id")]
    [InlineData("organizer_id")]
    [InlineData("actor_id")]
    [InlineData("evaluator_id")]
    [InlineData("creator_id")]
    [InlineData("player_id")]
    [InlineData("active_player_id")]
    [InlineData("winner_id")]
    [InlineData("ParticipantId")]
    [InlineData("TenantId")]
    [InlineData("ContributorId")]
    public void TheNameRule_RecognisesAUserReference(string column)
    {
        UserReferenceColumns.LooksLikeAUserReference(column).Should().BeTrue();
    }

    [Theory]
    [InlineData("id")]
    [InlineData("game_id")]
    [InlineData("SharedGameId")]
    [InlineData("user_library_entry_id")]
    [InlineData("session_id")]
    [InlineData("correlation_id")]
    [InlineData("owner_type")]
    [InlineData("source_event_id")]
    public void TheNameRule_IgnoresWhatIsNotAUserReference(string column)
    {
        UserReferenceColumns.LooksLikeAUserReference(column).Should().BeFalse();
    }

    [Fact]
    public void TheDetector_ReportsAUserLikeGuidColumnWithoutAForeignKey()
    {
        var keys = Detect().Select(c => c.Key).ToList();

        keys.Should().BeEquivalentTo(
            new[] { "probe_notes.created_by", "probe_notes.ReviewingAdminId", "probe_notes.author_id" },
            "the three Guid columns with a user's name and no foreign key, whatever the case and the underscores");
    }

    [Fact]
    public void TheDetector_SkipsAForeignKeyToUsers_AForeignKeyElsewhere_OtherTypes_AndExcludedTables()
    {
        var keys = Detect().Select(c => c.Key).ToList();

        keys.Should().NotContain("probe_notes.owner_user_id", "it has its foreign key to users");
        keys.Should().NotContain("probe_notes.owner_game_id", "its foreign key points elsewhere: it is not a user");
        keys.Should().NotContain("probe_notes.updated_by", "a string is not the id of a user row");
        keys.Should().NotContain("probe_notes.game_id", "its name is not a user's");
        keys.Should().NotContain("probe_views.user_id", "a table excluded from the migrations has no constraints");
    }

    private static IReadOnlyList<UserReferenceColumn> Detect()
    {
        using var context = new ProbeContext();
        return UserReferenceColumns.FindWithoutForeignKey(
            context.GetService<IDesignTimeModel>().Model, typeof(ProbeUser));
    }

    private static MeepleAiDbContext CreateModelOnlyContext()
    {
        // Nessuna connessione viene aperta: costruire il modello non tocca il database. Npgsql, non InMemory: è il
        // provider dello schema vero, e tabelle e chiavi esterne sono relazionali.
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=model_only",
                o => o.UseVector()) // #3547: richiesto dal modello
            .Options;

        return new MeepleAiDbContext(options, Mock.Of<IMediator>(), Mock.Of<IDomainEventCollector>());
    }

    internal sealed class ProbeUser
    {
        public Guid Id { get; set; }
    }

    internal sealed class ProbeGame
    {
        public Guid Id { get; set; }
    }

    internal sealed class ProbeNote
    {
        public Guid Id { get; set; }
        public Guid CreatedBy { get; set; }
        public Guid? ReviewingAdminId { get; set; }
        public Guid AuthorId { get; set; }
        public Guid? OwnerUserId { get; set; }
        public Guid OwnerGameId { get; set; }
        public string? UpdatedBy { get; set; }
        public Guid GameId { get; set; }
    }

    internal sealed class ProbeView
    {
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
    }

    private sealed class ProbeContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseNpgsql("Host=localhost;Database=model_only");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ProbeUser>().ToTable("probe_users");
            modelBuilder.Entity<ProbeGame>().ToTable("probe_games");
            modelBuilder.Entity<ProbeView>().ToTable("probe_views", t => t.ExcludeFromMigrations());
            modelBuilder.Entity<ProbeView>().Property(v => v.UserId).HasColumnName("user_id");

            var note = modelBuilder.Entity<ProbeNote>();
            note.ToTable("probe_notes");
            note.Property(n => n.CreatedBy).HasColumnName("created_by");
            note.Property(n => n.AuthorId).HasColumnName("author_id");
            note.Property(n => n.OwnerUserId).HasColumnName("owner_user_id");
            note.Property(n => n.OwnerGameId).HasColumnName("owner_game_id");
            note.Property(n => n.UpdatedBy).HasColumnName("updated_by");
            note.Property(n => n.GameId).HasColumnName("game_id");
            note.HasOne<ProbeUser>().WithMany().HasForeignKey(n => n.OwnerUserId).OnDelete(DeleteBehavior.SetNull);
            note.HasOne<ProbeGame>().WithMany().HasForeignKey(n => n.OwnerGameId).OnDelete(DeleteBehavior.Cascade);
        }
    }
}

/// <summary>Una colonna con l'aspetto del riferimento a un utente e nessuna chiave esterna.</summary>
internal sealed record UserReferenceColumn(string Table, string Column, string Entity, string Property, bool IsNullable)
{
    /// <summary><c>tabella.colonna</c>, come la scrive il database.</summary>
    public string Key => $"{Table}.{Column}";

    public string Describe() =>
        $"{Key} ({Entity}.{Property}, {(IsNullable ? "nullable" : "NOT NULL")}): no foreign key to users";
}

/// <summary>
/// Le colonne del modello che hanno l'aspetto di un riferimento a un utente e nessuna chiave esterna: tipo
/// <see cref="Guid"/> (anche dopo una conversione), su una tabella che le migrazioni creano.
/// </summary>
/// <remarks>
/// Va letto il modello di design (<c>IDesignTimeModel</c>), lo stesso da cui nascono le migrazioni, come in
/// <see cref="UserDeletionBlockers"/>.
/// </remarks>
internal static class UserReferenceColumns
{
    /// <summary>I ruoli che, seguiti da <c>id</c>, nominano una persona: <c>author_id</c>, <c>ActivePlayerId</c>.</summary>
    private static readonly string[] PersonRoles =
    [
        "actor", "approver", "assignee", "author", "contributor", "creator", "curator", "evaluator", "host", "invitee",
        "inviter", "member", "moderator", "organizer", "participant", "player", "recipient", "requester", "reviewer",
        "sender", "tenant", "uploader", "voter", "winner",
    ];

    /// <summary>
    /// Se il nome di una colonna è quello di un riferimento a un utente. Si confronta senza maiuscole e senza trattini
    /// bassi, così <c>created_by_user_id</c> e <c>CreatedByUserId</c> sono lo stesso nome.
    /// </summary>
    public static bool LooksLikeAUserReference(string column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        var name = column.Replace("_", string.Empty, StringComparison.Ordinal);

        return EndsWith("userid") || EndsWith("by") || EndsWith("byid") || EndsWith("adminid")
            || (name.StartsWith("owner", StringComparison.OrdinalIgnoreCase) && EndsWith("id"))
            || PersonRoles.Any(role => EndsWith(role + "id"));

        bool EndsWith(string suffix) => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<UserReferenceColumn> FindWithoutForeignKey(IModel model, Type userType)
    {
        ArgumentNullException.ThrowIfNull(model);
        _ = model.FindEntityType(userType) ?? throw new InvalidOperationException($"{userType.Name} is not in the model");

        // Una tabella condivisa da più tipi (gerarchie, tabelle divise) dà la stessa colonna più volte: una basta.
        var found = new Dictionary<string, UserReferenceColumn>(StringComparer.Ordinal);
        foreach (var entityType in model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            if (tableName is null || entityType.IsTableExcludedFromMigrations())
            {
                continue; // niente tabella, o una che le migrazioni non creano: niente vincoli
            }

            var table = StoreObjectIdentifier.Table(tableName, entityType.GetSchema());
            foreach (var property in entityType.GetDeclaredProperties())
            {
                var storedType = property.GetValueConverter()?.ProviderClrType ?? property.ClrType;
                if ((Nullable.GetUnderlyingType(storedType) ?? storedType) != typeof(Guid))
                {
                    continue;
                }

                // Una proprietà dentro una colonna JSON non ha una colonna sua.
                var column = property.GetColumnName(table);
                if (column is null || !LooksLikeAUserReference(column))
                {
                    continue;
                }

                // Con una chiave esterna verso users la regola di cancellazione la controlla l'altro test; verso un'altra
                // tabella non è un utente.
                if (property.GetContainingForeignKeys().Any())
                {
                    continue;
                }

                var candidate = new UserReferenceColumn(
                    tableName, column, entityType.ClrType.Name, property.Name, property.IsNullable);
                found.TryAdd(candidate.Key, candidate);
            }
        }

        return found.Values
            .OrderBy(c => c.Table, StringComparer.Ordinal)
            .ThenBy(c => c.Column, StringComparer.Ordinal)
            .ToList();
    }
}
