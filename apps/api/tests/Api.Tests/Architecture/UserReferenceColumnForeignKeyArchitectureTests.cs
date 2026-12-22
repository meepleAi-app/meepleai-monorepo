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
            ["llm_request_logs.user_id"] =
                "dopo sette giorni la pseudonimizzazione (#5511) ci scrive un hash, che non è un utente e una chiave " +
                "rifiuterebbe. Le righe dell'utente le cancella DeleteUserLlmDataCommand, che inviano entrambe le " +
                "cancellazioni dell'account (#5515)",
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
            // ---- Dell'utente: se ne va con lui, dopo i validatori degli inviti ----
            ["game_night_rsvps.user_id"] =
                "CASCADE: la risposta dell'utente a una serata; la serata resta. Prima InviteToGameNight e " +
                "CreateGameNight devono rifiutare un invitato che non è un utente: con la chiave, un id inventato " +
                "diventa un 500",
            ["notification_queue_items.recipient_user_id"] =
                "CASCADE: le notifiche in coda per l'utente; insieme a game_night_rsvps, perché il dispatcher le " +
                "scrive per gli stessi invitati",
            ["notifications.user_id"] =
                "CASCADE: le notifiche dell'utente; insieme a game_night_rsvps, e SlackNotificationProcessorJob ne " +
                "crea per id che possono non essere più utenti",

            // ---- Restano agli altri, con l'autore a NULL: la colonna diventa nullable ----
            ["game_books.created_by"] =
                "SET NULL, diventa nullable: il libro comunitario resta (quello personale va con owner_user_id); il " +
                "seeder può scrivere Guid.Empty, da pulire nella migrazione",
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
            ["session_invites.created_by_user_id"] = "SET NULL, diventa nullable: l'host; nessuno legge la colonna",
            ["session_tracking_score_entries.created_by"] = "SET NULL, diventa nullable: chi ha scritto il punteggio",
            ["session_tracking_sessions.created_by"] =
                "SET NULL, diventa nullable: la sessione resta ai partecipanti, user_id è già SET NULL",
            ["share_requests.created_by"] = "SET NULL, diventa nullable: sempre uguale a share_requests.user_id",
            ["ToolkitVersions.PublishedBy"] =
                "SET NULL, diventa nullable: la versione pubblicata resta a chi l'ha installata",
            ["vision_snapshots.user_id"] =
                "SET NULL, diventa nullable: la foto della partita resta, per analogia con la decisione sulle foto",
            ["whiteboard_states.last_modified_by"] = "SET NULL, diventa nullable: la lavagna della sessione resta",

            // ---- Tracce admin, anonime: la colonna diventa nullable, o un lettore va rivisto prima ----
            ["ab_test_variants.evaluator_id"] = "SET NULL, diventa nullable: l'admin che ha valutato (tipo owned)",
            ["admin_rag_strategies.created_by"] = "SET NULL, diventa nullable: configurazione admin",
            ["audit_logs.impersonated_user_id"] =
                "come audit_logs.UserId: nonostante il nome è l'admin che agisce durante un'impersonazione " +
                "(AuditLoggingBehavior), e la riga la scrive l'outbox dopo; se l'admin se ne va nel frattempo, una " +
                "chiave farebbe fallire la scrittura",
            ["batch_jobs.CreatedBy"] = "SET NULL, diventa nullable: l'admin che ha lanciato il job",
            ["catalog_seed_drafts.created_by_user_id"] = "SET NULL, diventa nullable: l'admin che ha accodato",
            ["document_evaluation_runs.TriggeredByAdminId"] =
                "SET NULL, diventa nullable: chi ha avviato la valutazione (l'impersonato, durante un'impersonazione)",
            ["game_cover_assignments.created_by"] = "SET NULL, diventa nullable: admin o editor; la copertina resta",
            ["game_state_templates.created_by"] = "SET NULL, diventa nullable: admin o editor; il template resta",
            ["mechanic_analyses.created_by"] =
                "SET NULL, diventa nullable: l'admin che ha avviato l'estrazione; le transizioni automatiche lo usano " +
                "come attore e rifiutano Guid.Empty, quindi serve un attore di sistema",
            ["mechanic_analyses.reviewed_by"] =
                "SET NULL, insieme a created_by: le transizioni automatiche (AutoRejectFromDraft, " +
                "MarkAsPartiallyExtracted) ci copiano created_by, e finché quella resta senza chiave può tenere l'id " +
                "di un admin che non c'è più; con la chiave solo su reviewed_by la transizione fallirebbe con 23503",
            ["mechanic_card_audit_log.actor_id"] =
                "SET NULL, diventa nullable: l'admin che pubblica; la costante 0000…0001 dell'auto-soppressione " +
                "diventa NULL, anche nella migrazione",
            ["mechanic_cards.published_by"] = "SET NULL, diventa nullable: l'admin che ha pubblicato la card",
            ["mechanic_cards.suppressed_by"] =
                "SET NULL: oggi contiene solo la costante 0000…0001 dell'auto-soppressione, che diventa NULL",
            ["mechanic_golden_claims.curator_user_id"] =
                "SET NULL, diventa nullable: l'admin curatore; il seeder può scrivere Guid.Empty",
            ["mechanic_status_audit.actor_id"] = "SET NULL, diventa nullable: traccia admin",
            ["mechanic_suppression_audit.actor_id"] = "SET NULL, diventa nullable: traccia admin del takedown",
            ["playground_test_scenarios.created_by"] = "SET NULL, diventa nullable: configurazione admin condivisa",
            ["provider_credentials.rotated_by_user_id"] =
                "SET NULL, diventa nullable: la riga è la chiave attiva del provider, una CASCADE la cancellerebbe",
            ["provider_probe_audit_entries.actor_id"] = "SET NULL, diventa nullable: traccia admin",
            ["rag_executions.executed_by_user_id"] = "SET NULL, diventa nullable: l'admin che ha lanciato il replay",
            ["rulebook_analyses.created_by"] = "SET NULL, diventa nullable: admin o editor; l'analisi resta al catalogo",
            ["share_requests.reviewing_admin_id"] =
                "SET NULL: ExpireLock, ReleaseReview e Approve leggono _reviewingAdminId!.Value, e con NULL una " +
                "richiesta in revisione resterebbe bloccata; vanno rivisti prima",
            ["shared_game_delete_requests.requested_by"] = "SET NULL, diventa nullable: l'editor che ha chiesto",
            ["shared_game_documents.created_by"] = "SET NULL, diventa nullable: admin o editor; l'associazione resta",
            ["shared_games.created_by"] =
                "SET NULL, diventa nullable: admin, editor o l'utente che ha proposto il gioco; il seeder può " +
                "scrivere Guid.Empty",
            ["users.InvitedByUserId"] =
                "SET NULL: ActivateFromInvitation legge InvitedByUserId!.Value, e con NULL un invitato ancora in " +
                "attesa non potrebbe attivare l'account; va rivisto prima",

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

            // ---- Decise dall'utente il 2026-12-22 (#5515, issuecomment-7953420135) ----
            ["ab_test_sessions.created_by"] =
                "CASCADE: spazio privato dell'admin, l'elenco filtra per autore",
            ["ai_request_logs.UserId"] =
                "il comando mette l'id a NULL e svuota il testo delle domande; le righe restano, con conteggi e costi",
            ["audit_logs.UserId"] =
                "nessuna chiave: il comando mette a NULL l'id nelle righe passate dell'utente. La riga " +
                "GdprAccountDeleted, che l'outbox scrive dopo la cancellazione, lo tiene come prova",
            ["contributors.user_id"] = "SET NULL: il credito sul gioco del catalogo resta, anonimo",
            ["cost_scenarios.CreatedByUserId"] = "CASCADE: scenari privati dell'admin, l'elenco filtra per autore",
            ["domain_event_logs.UserId"] =
                "il comando mette l'id a NULL e svuota il payload; se un evento della cancellazione scrive una riga " +
                "con l'id che se ne va, la colonna segue audit_logs.UserId",
            ["game_analytics_events.user_id"] =
                "prima l'id dalla sessione invece che dal corpo della richiesta, poi SET NULL",
            ["game_night_invitations.responded_by_user_id"] =
                "CASCADE: NULL vuol dire ospite senza account, e SET NULL farebbe ricomparire l'utente come ospite",
            ["pdf_documents.ContributorId"] =
                "prima un booleano del contributo, ricavato dalla colonna, al posto del marcatore; poi SET NULL",
            ["rag_pipeline_strategies.created_by_user_id"] =
                "CASCADE per le strategie private, SET NULL per i template condivisi",
            ["resource_forecasts.CreatedByUserId"] =
                "CASCADE: previsioni private dell'admin, l'elenco filtra per autore",
            ["security_audit_logs.ActorUserId"] =
                "il comando mette l'id a NULL e svuota IP e user agent; le righe restano",
            ["security_audit_logs.TargetUserId"] = "come security_audit_logs.ActorUserId",
            ["user_sessions.impersonated_by_user_id"] =
                "CASCADE: una sessione viva; SET NULL la trasformerebbe in una sessione normale dell'impersonato",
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
