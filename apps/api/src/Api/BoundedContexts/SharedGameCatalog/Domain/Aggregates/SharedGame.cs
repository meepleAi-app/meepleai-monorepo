using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.SharedKernel.Domain.Covers;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;

/// <summary>
/// Aggregate root representing a shared game in the catalog.
/// Manages game core information, gameplay details, and publication status.
/// </summary>
public sealed class SharedGame : AggregateRoot<Guid>
{
    // Identity
    private Guid _id;
    private int? _bggId;
    private Guid? _agentDefinitionId;

    // Core Info
    private string _title = string.Empty;
    private int _yearPublished;
    private string _description = string.Empty;

    // Gameplay
    private int _minPlayers;
    private int _maxPlayers;
    private int _playingTimeMinutes;
    private int _minAge;

    // Ratings
    private decimal? _complexityRating;
    private decimal? _averageRating;

    // Media
    private string _imageUrl = string.Empty;
    private string _thumbnailUrl = string.Empty;

    // Rules
    private GameRules? _rules;

    // RAG Access
    private bool _isRagPublic;

    // #5305 — la tinta scelta da un admin (null = automatica, dalla copertina)
    private GameTint? _tintOverride;

    // Status & Metadata
    private GameStatus _status;
    private GameDataStatus _gameDataStatus = GameDataStatus.Complete;
    private bool _hasUploadedPdf;
    // Issue #1852: L4 PDF cover key, denormalized from PdfDocumentEntity.CoverR2Key
    // via PdfCoverGeneratedEventHandler. Set via SetPdfCoverR2Key().
    private string? _pdfCoverR2Key;
    // #3590 Slice B: L2.5 BGG cover key, ri-ospitata dal re-upload server-to-server admin
    // (ADR-059 §2). Set via SetBggCover(). Prima di #3590 questa colonna NON era sull'aggregato:
    // il mapper del repository non la leggeva né la scriveva, e siccome Update() rimappa un grafo
    // detached (tutte le colonne Modified) ogni load-modify-save emetteva
    // `SET bgg_cover_r2_key = NULL`, cancellando silenziosamente la cover.
    private string? _bggCoverR2Key;
    // Issue #1823 Phase B M8: Wikidata cover state. Set via SetWikidataCover()
    // after successful enrichment orchestration (M3 SPARQL + M4 license + M6
    // WebP + M7 R2 upload). QID itself is set independently via
    // AssignWikidataQid() (typically by the M9 scheduler resolving from the
    // catalog seed pipeline).
    private string? _wikidataQid;
    private string? _wikidataCoverR2Key;
    private string? _wikidataCoverLicense;
    private string? _wikidataCoverAttribution;
    private string? _wikidataCoverSourceUrl;
    private DateTime? _wikidataQidLastVerifiedAt;
    // Epic #3470 Slice 3a — admin manual cover (URL path): the pinned source's R2 key plus the
    // attested license/attribution/source URL and who attested it, when.
    private string? _manualCoverR2Key;
    private string? _manualCoverLicense;
    private string? _manualCoverAttribution;
    private string? _manualCoverSourceUrl;
    private Guid? _manualCoverAttestedBy;
    private DateTime? _manualCoverAttestedAt;
    private bool _isDeleted;
    private Guid? _createdBy;
    private Guid? _modifiedBy;
    private DateTime _createdAt;
    private DateTime? _modifiedAt;

    // Collections (navigation properties)
    private readonly List<GameDesigner> _designers = new();
    private readonly List<GamePublisher> _publishers = new();
    private readonly List<GameCategory> _categories = new();
    private readonly List<GameMechanic> _mechanics = new();
    private readonly List<GameFaq> _faqs = new();
    private readonly List<GameErrata> _erratas = new();
    private readonly List<QuickQuestion> _quickQuestions = new();
    private readonly List<Contributor> _contributors = new();
    // Epic #3470: admin per-context cover assignments (child collection).
    private readonly List<GameCoverAssignment> _coverAssignments = new();

    /// <summary>
    /// Gets the unique identifier of this game.
    /// </summary>
    public new Guid Id => _id;

    /// <summary>
    /// Gets the BoardGameGeek ID if imported from BGG.
    /// </summary>
    public int? BggId => _bggId;

    /// <summary>
    /// Gets the ID of the linked AgentDefinition, if any.
    /// Issue #4228: SharedGame and PrivateGame → AgentDefinition relationship
    /// </summary>
    public Guid? AgentDefinitionId => _agentDefinitionId;

    /// <summary>
    /// Gets the game title.
    /// </summary>
    public string Title => _title;

    /// <summary>
    /// Gets the year the game was published.
    /// </summary>
    public int YearPublished => _yearPublished;

    /// <summary>
    /// Gets the game description.
    /// </summary>
    public string Description => _description;

    /// <summary>
    /// Gets the minimum number of players.
    /// </summary>
    public int MinPlayers => _minPlayers;

    /// <summary>
    /// Gets the maximum number of players.
    /// </summary>
    public int MaxPlayers => _maxPlayers;

    /// <summary>
    /// Gets the typical playing time in minutes.
    /// </summary>
    public int PlayingTimeMinutes => _playingTimeMinutes;

    /// <summary>
    /// Gets the minimum recommended age.
    /// </summary>
    public int MinAge => _minAge;

    /// <summary>
    /// Gets the complexity rating (1.0 - 5.0).
    /// </summary>
    public decimal? ComplexityRating => _complexityRating;

    /// <summary>
    /// Gets the average user rating (1.0 - 10.0).
    /// </summary>
    public decimal? AverageRating => _averageRating;

    /// <summary>
    /// Gets the URL to the game's main image.
    /// </summary>
    public string ImageUrl => _imageUrl;

    /// <summary>
    /// Gets the URL to the game's thumbnail image.
    /// </summary>
    public string ThumbnailUrl => _thumbnailUrl;

    /// <summary>
    /// Gets the game rules.
    /// </summary>
    public GameRules? Rules => _rules;

    /// <summary>
    /// Gets the publication status of this game.
    /// </summary>
    public GameStatus Status => _status;

    /// <summary>
    /// Gets the data completeness status.
    /// Separate from GameStatus (publication lifecycle).
    /// </summary>
    public GameDataStatus GameDataStatus => _gameDataStatus;

    /// <summary>
    /// Gets whether this game has an uploaded PDF document.
    /// Cached flag updated via domain events.
    /// </summary>
    public bool HasUploadedPdf => _hasUploadedPdf;

    /// <summary>
    /// Gets the R2 key of the generated PDF cover image, if available.
    /// Denormalized from PdfDocumentEntity.CoverR2Key via PdfCoverGeneratedEventHandler.
    /// Issue #1852.
    /// </summary>
    public string? PdfCoverR2Key => _pdfCoverR2Key;

    /// <summary>
    /// Chiave R2 della cover BGG ri-ospitata (layer L2.5). Scritta dal re-upload
    /// server-to-server admin, legittimo per ADR-059 §2; MAI da un URL arbitrario, path che
    /// <see cref="Api.SharedKernel.Infrastructure.Http.BggHostDenyList"/> sbarra per il ban #2123.
    /// </summary>
    public string? BggCoverR2Key => _bggCoverR2Key;

    /// <summary>
    /// Gets the Wikidata QID identifying this game on Wikidata (e.g. <c>"Q98056728"</c>).
    /// Set by <see cref="AssignWikidataQid"/> when the catalog seed pipeline resolves
    /// a match. Read by the M8 cover enrichment orchestrator to issue the
    /// <c>wdt:P18</c> SPARQL query. Issue #1823.
    /// </summary>
    public string? WikidataQid => _wikidataQid;

    /// <summary>
    /// Gets the R2 key of the L2 Wikidata-sourced cover image (WITHOUT <c>.webp</c>
    /// suffix, per the contract enforced by <c>CoverUrlResolver</c>). Issue #1823.
    /// </summary>
    public string? WikidataCoverR2Key => _wikidataCoverR2Key;

    /// <summary>
    /// Gets the whitelisted license identifier persisted alongside the Wikidata
    /// cover (e.g. <c>"CC BY-SA 4.0"</c>). Issue #1823 ADR DEC-3c.
    /// </summary>
    public string? WikidataCoverLicense => _wikidataCoverLicense;

    /// <summary>
    /// Gets the optional plain-text attribution credit extracted from the Commons
    /// <c>extmetadata.Artist</c> field. <see langword="null"/> for CC0 / public-domain
    /// works that omit the Artist field. Issue #1823.
    /// </summary>
    public string? WikidataCoverAttribution => _wikidataCoverAttribution;

    /// <summary>
    /// Gets the canonical Wikidata entity URL used as the attribution back-link
    /// (e.g. <c>https://www.wikidata.org/wiki/Q98056728</c>). Issue #1823.
    /// </summary>
    public string? WikidataCoverSourceUrl => _wikidataCoverSourceUrl;

    /// <summary>Epic #3470 Slice 3a — suffix-free R2 key of the admin manual cover, or null.</summary>
    public string? ManualCoverR2Key => _manualCoverR2Key;

    /// <summary>Epic #3470 Slice 3a — attested license of the manual cover (whitelisted at set time).</summary>
    public string? ManualCoverLicense => _manualCoverLicense;

    /// <summary>Epic #3470 Slice 3a — attribution of the manual cover, or null.</summary>
    public string? ManualCoverAttribution => _manualCoverAttribution;

    /// <summary>Epic #3470 Slice 3a — source URL the manual cover was fetched from.</summary>
    public string? ManualCoverSourceUrl => _manualCoverSourceUrl;

    /// <summary>Epic #3470 Slice 3a — admin who attested the manual cover's license.</summary>
    public Guid? ManualCoverAttestedBy => _manualCoverAttestedBy;

    /// <summary>Epic #3470 Slice 3a — UTC instant the manual cover was attested.</summary>
    public DateTime? ManualCoverAttestedAt => _manualCoverAttestedAt;

    /// <summary>
    /// Gets the timestamp of the last successful enrichment / re-verification of
    /// the Wikidata cover. Used by the M8 orchestrator to skip recently-enriched
    /// games (&lt; 90gg) and by the M15 quarterly re-verification cron.
    /// Issue #1823 ADR DEC-3i.
    /// </summary>
    public DateTime? WikidataQidLastVerifiedAt => _wikidataQidLastVerifiedAt;

    /// <summary>
    /// Gets whether this game has been soft-deleted.
    /// </summary>
    public bool IsDeleted => _isDeleted;

    /// <summary>
    /// Gets whether RAG access to this game's knowledge base is public (no ownership required).
    /// When false, users must declare ownership to access the game's RAG content.
    /// </summary>
    public bool IsRagPublic => _isRagPublic;

    /// <summary>
    /// #5305: la tinta scelta da un admin. <c>null</c> vuol dire automatica: vale quella calcolata dalla
    /// copertina, e senza quella Terracotta.
    /// </summary>
    public GameTint? TintOverride => _tintOverride;

    /// <summary>
    /// Gets the ID of the user who created this game entry.
    /// </summary>
    /// <remarks>
    /// #5515: <c>null</c> è il sistema (il seed del catalogo senza un admin, l'import da BGG in coda di un admin che
    /// non c'è più) oppure l'utente che ha cancellato l'account: la chiave verso users è SET NULL, e il gioco resta al
    /// catalogo. Non è mai <see cref="Guid.Empty"/>. Un <c>null</c> non coincide con nessun utente.
    /// </remarks>
    public Guid? CreatedBy => _createdBy;

    /// <summary>
    /// Gets the ID of the user who last modified this game entry.
    /// </summary>
    public Guid? ModifiedBy => _modifiedBy;

    /// <summary>
    /// Gets the creation timestamp.
    /// </summary>
    public DateTime CreatedAt => _createdAt;

    /// <summary>
    /// Gets the last modification timestamp.
    /// </summary>
    public DateTime? ModifiedAt => _modifiedAt;

    /// <summary>
    /// Token di concorrenza ottimistica (colonna di sistema PostgreSQL <c>xmin</c>, ADR-060).
    /// Stesso pattern di <see cref="MechanicCard.XminVersion"/>, <see cref="MechanicAnalysis.XminVersion"/>
    /// e <see cref="CertificationThresholdsConfig.XminVersion"/>.
    /// <para>
    /// Deve attraversare l'aggregato perché <c>SharedGameRepository.Update()</c> persiste un grafo
    /// <b>detached</b> (<c>MapToEntity</c> + <c>DbSet.Update()</c>): EF non ha una riga tracciata da
    /// cui ricavare l'<i>original value</i> del token, e usa quello che trova sulla proprietà. Se
    /// l'aggregato non lo trasportasse, il valore sarebbe <c>0</c> — che non è mai un xid reale —
    /// e ogni UPDATE emetterebbe <c>WHERE xmin = 0</c>, colpendo 0 righe e sollevando
    /// <c>DbUpdateConcurrencyException</c> anche <b>senza alcuna concorrenza</b> (#3651).
    /// </para>
    /// <para>
    /// Vale <c>0</c> per un aggregato appena creato con <c>Create()</c>: quel percorso è un INSERT,
    /// dove il token non viene usato ed è Postgres a valorizzarlo.
    /// </para>
    /// </summary>
    public uint XminVersion { get; private set; }

    /// <summary>
    /// Gets the designers who created this game.
    /// </summary>
    public IReadOnlyCollection<GameDesigner> Designers => _designers.AsReadOnly();

    /// <summary>
    /// Gets the publishers who published this game.
    /// </summary>
    public IReadOnlyCollection<GamePublisher> Publishers => _publishers.AsReadOnly();

    /// <summary>
    /// Gets the categories this game belongs to.
    /// </summary>
    public IReadOnlyCollection<GameCategory> Categories => _categories.AsReadOnly();

    /// <summary>
    /// Gets the mechanics this game uses.
    /// </summary>
    public IReadOnlyCollection<GameMechanic> Mechanics => _mechanics.AsReadOnly();

    /// <summary>
    /// Gets the FAQs for this game.
    /// </summary>
    public IReadOnlyCollection<GameFaq> Faqs => _faqs.AsReadOnly();

    /// <summary>
    /// Gets the errata for this game.
    /// </summary>
    public IReadOnlyCollection<GameErrata> Erratas => _erratas.AsReadOnly();

    /// <summary>
    /// Gets the quick questions for this game.
    /// </summary>
    public IReadOnlyCollection<QuickQuestion> QuickQuestions => _quickQuestions.AsReadOnly();

    /// <summary>
    /// Gets the contributors who have contributed to this game.
    /// </summary>
    public IReadOnlyCollection<Contributor> Contributors => _contributors.AsReadOnly();

    /// <summary>
    /// Gets the admin per-context cover assignments (epic #3470). Hydrated only
    /// when the caller eager-loaded the navigation (else empty, like the other
    /// aggregate collections). At most one entry per <see cref="CoverContext"/>.
    /// </summary>
    public IReadOnlyCollection<GameCoverAssignment> CoverAssignments => _coverAssignments.AsReadOnly();

    /// <summary>
    /// Parameterless constructor for EF Core.
    /// </summary>
    private SharedGame() : base()
    {
    }

    /// <summary>
    /// Private constructor for creating a new SharedGame instance (with validation and events).
    /// </summary>
    private SharedGame(
        Guid id,
        string title,
        int yearPublished,
        string description,
        int minPlayers,
        int maxPlayers,
        int playingTimeMinutes,
        int minAge,
        decimal? complexityRating,
        decimal? averageRating,
        string imageUrl,
        string thumbnailUrl,
        GameRules? rules,
        Guid? createdBy,
        int? bggId = null) : base(id)
    {
        _id = id;
        _title = title;
        _yearPublished = yearPublished;
        _description = description;
        _minPlayers = minPlayers;
        _maxPlayers = maxPlayers;
        _playingTimeMinutes = playingTimeMinutes;
        _minAge = minAge;
        _complexityRating = complexityRating;
        _averageRating = averageRating;
        _imageUrl = imageUrl;
        _thumbnailUrl = thumbnailUrl;
        _rules = rules;
        _status = GameStatus.Draft;
        _isDeleted = false;
        _createdBy = createdBy;
        _createdAt = DateTime.UtcNow;
        _bggId = bggId;
    }

    /// <summary>
    /// Internal constructor for reconstituting a SharedGame from persistence.
    /// Used only by the repository. Does not raise domain events.
    /// </summary>
    /// <remarks>
    /// #5515: <paramref name="createdBy"/> è nullable come la colonna. Un NULL letto in un <see cref="Guid"/> diventerebbe
    /// <see cref="Guid.Empty"/> senza errori, e il salvataggio successivo fallirebbe sulla chiave verso users (23503).
    /// </remarks>
    internal SharedGame(
        Guid id,
        string title,
        int yearPublished,
        string description,
        int minPlayers,
        int maxPlayers,
        int playingTimeMinutes,
        int minAge,
        decimal? complexityRating,
        decimal? averageRating,
        string imageUrl,
        string thumbnailUrl,
        GameRules? rules,
        GameStatus status,
        Guid? createdBy,
        Guid? modifiedBy,
        DateTime createdAt,
        DateTime? modifiedAt,
        bool isDeleted,
        int? bggId = null,
        Guid? agentDefinitionId = null,
        GameDataStatus gameDataStatus = GameDataStatus.Complete,
        bool hasUploadedPdf = false,
        string? pdfCoverR2Key = null,
        string? wikidataQid = null,
        string? wikidataCoverR2Key = null,
        string? wikidataCoverLicense = null,
        string? wikidataCoverAttribution = null,
        string? wikidataCoverSourceUrl = null,
        DateTime? wikidataQidLastVerifiedAt = null,
        string? manualCoverR2Key = null,
        string? manualCoverLicense = null,
        string? manualCoverAttribution = null,
        string? manualCoverSourceUrl = null,
        Guid? manualCoverAttestedBy = null,
        DateTime? manualCoverAttestedAt = null,
        string? bggCoverR2Key = null,
        uint xminVersion = 0,
        bool isRagPublic = false,
        GameTint? tintOverride = null) : base(id)
    {
        XminVersion = xminVersion;
        _id = id;
        _title = title;
        _yearPublished = yearPublished;
        _description = description;
        _minPlayers = minPlayers;
        _maxPlayers = maxPlayers;
        _playingTimeMinutes = playingTimeMinutes;
        _minAge = minAge;
        _complexityRating = complexityRating;
        _averageRating = averageRating;
        _imageUrl = imageUrl;
        _thumbnailUrl = thumbnailUrl;
        _rules = rules;
        _status = status;
        _gameDataStatus = gameDataStatus;
        _hasUploadedPdf = hasUploadedPdf;
        _pdfCoverR2Key = pdfCoverR2Key;
        _bggCoverR2Key = bggCoverR2Key;
        _wikidataQid = wikidataQid;
        _wikidataCoverR2Key = wikidataCoverR2Key;
        _wikidataCoverLicense = wikidataCoverLicense;
        _wikidataCoverAttribution = wikidataCoverAttribution;
        _wikidataCoverSourceUrl = wikidataCoverSourceUrl;
        _wikidataQidLastVerifiedAt = wikidataQidLastVerifiedAt;
        _manualCoverR2Key = manualCoverR2Key;
        _manualCoverLicense = manualCoverLicense;
        _manualCoverAttribution = manualCoverAttribution;
        _manualCoverSourceUrl = manualCoverSourceUrl;
        _manualCoverAttestedBy = manualCoverAttestedBy;
        _manualCoverAttestedAt = manualCoverAttestedAt;
        _isDeleted = isDeleted;
        _createdBy = createdBy;
        _modifiedBy = modifiedBy;
        _createdAt = createdAt;
        _modifiedAt = modifiedAt;
        _bggId = bggId;
        _agentDefinitionId = agentDefinitionId;
        _isRagPublic = isRagPublic;
        _tintOverride = tintOverride;
    }

    /// <summary>
    /// Creates a new SharedGame with validation.
    /// </summary>
    /// <remarks>
    /// #5515: <c>createdBy</c> è chi crea il gioco, e <c>null</c> è il sistema: l'import da BGG in coda di un admin che
    /// ha cancellato l'account procede, e il gioco resta senza autore. Non è mai <see cref="Guid.Empty"/>: un id vuoto
    /// non è nessuno, e la chiave verso users lo rifiuterebbe al salvataggio. Le rotte di un utente passano sempre il
    /// suo id.
    /// </remarks>
    /// <returns>A new SharedGame instance in Draft status</returns>
    /// <exception cref="ArgumentException">Thrown when validation fails</exception>
    public static SharedGame Create(
        string title,
        int yearPublished,
        string description,
        int minPlayers,
        int maxPlayers,
        int playingTimeMinutes,
        int minAge,
        decimal? complexityRating,
        decimal? averageRating,
        string imageUrl,
        string thumbnailUrl,
        GameRules? rules,
        Guid? createdBy,
        int? bggId = null)
    {
        // Validation
        ValidateTitle(title);
        ValidateYear(yearPublished);
        ValidateDescription(description);
        ValidatePlayers(minPlayers, maxPlayers);
        ValidatePlayingTime(playingTimeMinutes);
        ValidateMinAge(minAge);
        ValidateComplexityRating(complexityRating);
        ValidateAverageRating(averageRating);
        // #5069: optional, as on UPDATE since #4090 (these columns are a deprecation tombstone; covers come from
        // CoverUrlResolver). Approving the proposal of a private game without an image had no URL to give and answered
        // 400. The HTTP create validator and EnrichFromBgg stay strict. A non-empty URL must still be absolute.
        ValidateOptionalImageUrl(imageUrl);
        ValidateOptionalThumbnailUrl(thumbnailUrl);

        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy cannot be empty", nameof(createdBy));

        var gameId = Guid.NewGuid();
        var game = new SharedGame(
            gameId,
            title,
            yearPublished,
            description,
            minPlayers,
            maxPlayers,
            playingTimeMinutes,
            minAge,
            complexityRating,
            averageRating,
            imageUrl,
            thumbnailUrl,
            rules,
            createdBy,
            bggId);

        game.AddDomainEvent(new SharedGameCreatedEvent(gameId, title, createdBy));

        return game;
    }

    #region Skeleton & Enrichment

    /// <summary>
    /// Valid state transitions for GameDataStatus.
    /// </summary>
    private static readonly Dictionary<GameDataStatus, HashSet<GameDataStatus>> ValidDataStatusTransitions = new()
    {
        [GameDataStatus.Skeleton] = [GameDataStatus.EnrichmentQueued],
        [GameDataStatus.EnrichmentQueued] = [GameDataStatus.Enriching],
        [GameDataStatus.Enriching] = [GameDataStatus.Enriched, GameDataStatus.Failed],
        [GameDataStatus.Enriched] = [GameDataStatus.PdfDownloading, GameDataStatus.Complete],
        [GameDataStatus.PdfDownloading] = [GameDataStatus.Complete, GameDataStatus.Enriched],
        [GameDataStatus.Failed] = [GameDataStatus.EnrichmentQueued],
        [GameDataStatus.Complete] = []
    };

    /// <summary>
    /// Creates a skeleton SharedGame with minimal data (title + optional BggId).
    /// Uses the private constructor directly, bypassing full validation.
    /// Only validates title. All other fields get zero/empty defaults.
    /// </summary>
    public static SharedGame CreateSkeleton(string title, Guid createdBy, TimeProvider timeProvider, int? bggId = null)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Title cannot be empty.", nameof(title));

        if (title.Length > 500)
            throw new ArgumentException("Title cannot exceed 500 characters.", nameof(title));

        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy cannot be empty.", nameof(createdBy));

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var game = new SharedGame
        {
            _id = Guid.NewGuid(),
            _title = title.Trim(),
            _yearPublished = 0,
            _description = string.Empty,
            _minPlayers = 0,
            _maxPlayers = 0,
            _playingTimeMinutes = 0,
            _minAge = 0,
            _complexityRating = null,
            _averageRating = null,
            _imageUrl = string.Empty,
            _thumbnailUrl = string.Empty,
            _rules = null,
            _status = GameStatus.Draft,
            _gameDataStatus = GameDataStatus.Skeleton,
            _isDeleted = false,
            _createdBy = createdBy,
            _bggId = bggId,
            _createdAt = now,
            _modifiedAt = now
        };

        return game;
    }

    /// <summary>
    /// Transitions the GameDataStatus to a new state, enforcing valid transitions.
    /// </summary>
    public void TransitionDataStatusTo(GameDataStatus newStatus)
    {
        if (!ValidDataStatusTransitions.TryGetValue(_gameDataStatus, out var validTargets) ||
            !validTargets.Contains(newStatus))
        {
            throw new InvalidOperationException(
                $"Cannot transition GameDataStatus from {_gameDataStatus} to {newStatus}.");
        }

        _gameDataStatus = newStatus;
    }

    /// <summary>
    /// Enriches this game with BGG data. Runs full domain validation.
    /// Must be in Enriching state.
    /// </summary>
    public void EnrichFromBgg(
        string description,
        int yearPublished,
        int minPlayers,
        int maxPlayers,
        int playingTimeMinutes,
        int minAge,
        decimal? complexityRating,
        decimal? averageRating,
        string imageUrl,
        string thumbnailUrl,
        string? rulebookUrl,
        int? bggId = null)
    {
        if (_gameDataStatus != GameDataStatus.Enriching)
            throw new InvalidOperationException(
                $"Cannot enrich game in {_gameDataStatus} state. Must be in Enriching state.");

        // Run full domain validation on enriched data
        ValidateDescription(description);
        ValidateYear(yearPublished);
        ValidatePlayers(minPlayers, maxPlayers);
        ValidatePlayingTime(playingTimeMinutes);
        ValidateMinAge(minAge);
        ValidateComplexityRating(complexityRating);
        ValidateAverageRating(averageRating);
        ValidateImageUrl(imageUrl);
        ValidateThumbnailUrl(thumbnailUrl);

        _description = description;
        _yearPublished = yearPublished;
        _minPlayers = minPlayers;
        _maxPlayers = maxPlayers;
        _playingTimeMinutes = playingTimeMinutes;
        _minAge = minAge;
        _complexityRating = complexityRating;
        _averageRating = averageRating;
        _imageUrl = imageUrl;
        _thumbnailUrl = thumbnailUrl;

        if (bggId.HasValue)
            _bggId = bggId.Value;

        if (!string.IsNullOrWhiteSpace(rulebookUrl))
            _rules = GameRules.CreateFromUrl(rulebookUrl);

        _gameDataStatus = GameDataStatus.Enriched;
        _modifiedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Partially enriches this aggregate from sparse catalog-seed provenance
    /// (Wikidata-primary, BGG fallback) at draft → game promotion. Issues #3147, #3154.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="EnrichFromBgg"/>, this is <b>lenient and stateless</b>:
    /// each scalar is applied only when present AND internally consistent;
    /// missing / implausible values are skipped rather than throwing, because
    /// catalog-seed provenance is frequently partial (a Wikidata entity may
    /// expose player counts but no year, a year but no playtime, etc.). It does
    /// <b>not</b> drive the <see cref="GameDataStatus"/> state machine — the
    /// aggregate stays a <c>Skeleton</c> so the BGG enrichment queue (#1874) can
    /// still complete it later. Audit fields are stamped only when something
    /// actually changed (mirrors <see cref="AssignWikidataQid"/>), so a no-op
    /// call (all fields absent / implausible) leaves the aggregate untouched.
    /// <para>Scope: <b>scalars only</b>, by design. Designers/publishers are NOT
    /// applied here — the <c>_designers</c>/<c>_publishers</c> aggregate collections
    /// are read-only through <c>SharedGameRepository</c> (<c>MapToEntity</c> maps no
    /// M:N navigation) and carry throwaway Guids. Wikidata designers/publishers are
    /// instead persisted as M:N links by the repository's get-or-create-by-name
    /// resolver, fed RAW NAMES from the seed handler (#3153) — never routed through
    /// this method or <c>AddDesigner</c>.</para>
    /// </remarks>
    /// <param name="yearPublished">Publication year (Wikidata P577); applied when in <c>1901..currentYear+1</c>.</param>
    /// <param name="minPlayers">Minimum player count (P1872).</param>
    /// <param name="maxPlayers">
    /// Maximum player count (P1873). The pair is applied together only when
    /// <c>min &gt; 0 &amp;&amp; max &gt;= min</c> — we never persist a nonsensical
    /// range such as "3–0 players" from a lone <paramref name="minPlayers"/>.
    /// </param>
    /// <param name="playingTimeMinutes">Playing time in minutes (P2047); applied when &gt; 0.</param>
    /// <param name="modifiedBy">The actor (approving admin) performing the enrichment.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="modifiedBy"/> is <see cref="Guid.Empty"/>.</exception>
    public void EnrichFromProvenance(
        int? yearPublished,
        int? minPlayers,
        int? maxPlayers,
        int? playingTimeMinutes,
        Guid modifiedBy)
    {
        if (modifiedBy == Guid.Empty)
            throw new ArgumentException("ModifiedBy cannot be empty.", nameof(modifiedBy));

        var changed = false;

        // Year — plausibility mirrors ValidateYear bounds but SKIPS instead of throwing.
        if (yearPublished is int year && year > 1900 && year <= DateTime.UtcNow.Year + 1)
        {
            _yearPublished = year;
            changed = true;
        }

        // Player counts — applied as a consistent PAIR only (never a min without a
        // max >= min), so a partial Wikidata entity can't persist a broken range.
        if (minPlayers is int min && maxPlayers is int max && min > 0 && max >= min)
        {
            _minPlayers = min;
            _maxPlayers = max;
            changed = true;
        }

        if (playingTimeMinutes is int playtime && playtime > 0)
        {
            _playingTimeMinutes = playtime;
            changed = true;
        }

        if (changed)
        {
            _modifiedBy = modifiedBy;
            _modifiedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Marks this game as complete (no PDF needed or PDF already handled).
    /// Must be in Enriched state.
    /// </summary>
    public void MarkDataComplete()
    {
        TransitionDataStatusTo(GameDataStatus.Complete);
    }

    /// <summary>
    /// #4401: the PDF import wizard creates the game as a skeleton before uploading the rulebook,
    /// and fills it with the metadata the admin reviewed. Once filled there is nothing left to
    /// enrich: the game is complete.
    /// </summary>
    /// <remarks>
    /// A named exception to <see cref="ValidDataStatusTransitions"/>, which keeps a skeleton away
    /// from <see cref="GameDataStatus.Complete"/> on purpose: on the enrichment path a skeleton has
    /// no data yet. Left a skeleton, the imported game would be picked up by "enqueue all
    /// skeletons" and its reviewed metadata overwritten from BGG.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The game is not a skeleton, or its data is incomplete.</exception>
    public void CompleteFromReviewedImport(Guid modifiedBy)
    {
        if (_gameDataStatus != GameDataStatus.Skeleton)
            throw new InvalidOperationException(
                $"Only a skeleton can be completed by the import wizard; this game is {_gameDataStatus}.");

        if (modifiedBy == Guid.Empty)
            throw new ArgumentException("ModifiedBy cannot be empty.", nameof(modifiedBy));

        // The skeleton's zero defaults must be gone: the import fills them through UpdateInfo first.
        ValidateYear(_yearPublished);
        ValidateDescription(_description);
        ValidatePlayers(_minPlayers, _maxPlayers);
        ValidatePlayingTime(_playingTimeMinutes);

        _gameDataStatus = GameDataStatus.Complete;
        _modifiedBy = modifiedBy;
        _modifiedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Sets the HasUploadedPdf flag. Called by event handler when PDF upload completes.
    /// </summary>
    public void SetHasUploadedPdf()
    {
        _hasUploadedPdf = true;
    }

    /// <summary>
    /// Records the L4 PDF cover R2 key. Called by PdfCoverGeneratedEventHandler.
    /// Idempotent: returns silently when the supplied key matches the current value.
    /// Issue #1852.
    /// </summary>
    public void SetPdfCoverR2Key(string coverR2Key)
    {
        if (string.IsNullOrWhiteSpace(coverR2Key))
            throw new ArgumentException("Cover R2 key cannot be empty", nameof(coverR2Key));

        if (string.Equals(_pdfCoverR2Key, coverR2Key, StringComparison.Ordinal))
            return;

        _pdfCoverR2Key = coverR2Key;
        InvalidateCropsDerivedFrom(CoverAssignmentSource.Pdf);
    }

    /// <summary>
    /// #3590 Slice B — registra la chiave R2 della cover BGG ri-ospitata (layer L2.5).
    /// Idempotente: ritorna senza effetti se la chiave coincide con quella corrente.
    /// <para>
    /// La sorgente è l'immagine che BGG espone per il <c>BggId</c> del gioco, scaricata dal path
    /// server-to-server admin (ADR-059 §2). Questo metodo NON è una via per aggirare
    /// <see cref="Api.SharedKernel.Infrastructure.Http.BggHostDenyList"/>: quella deny-list
    /// protegge il campo cover manuale a URL libero, dove un host geekdo resta bandito (#2123).
    /// </para>
    /// </summary>
    public void SetBggCover(string coverR2Key)
    {
        if (string.IsNullOrWhiteSpace(coverR2Key))
            throw new ArgumentException("Cover R2 key cannot be empty", nameof(coverR2Key));

        if (string.Equals(_bggCoverR2Key, coverR2Key, StringComparison.Ordinal))
            return;

        _bggCoverR2Key = coverR2Key;
        InvalidateCropsDerivedFrom(CoverAssignmentSource.Bgg);
    }

    /// <summary>
    /// Issue #3615 — drops the rendered per-context crops pinned to <paramref name="source"/>,
    /// because the base image they were derived from has just been replaced.
    ///
    /// <para>
    /// Called from the base-cover setters AFTER their idempotency guard, so a re-write of the same
    /// key changes nothing. Only assignments pinned to that exact source are touched: a Social crop
    /// of the Wikidata cover is unaffected by the PDF pipeline regenerating its own image.
    /// </para>
    /// <para>
    /// Without this the crop keeps serving the OLD image indefinitely — nothing regenerates it, and
    /// the staleness is invisible because the assignment row still looks perfectly valid.
    /// </para>
    /// </summary>
    private void InvalidateCropsDerivedFrom(CoverAssignmentSource source)
    {
        foreach (var assignment in _coverAssignments.Where(a => a.Source == source))
        {
            assignment.InvalidateGeneratedCrop();
        }
    }

    /// <summary>
    /// Wikidata QID format guard. <c>^Q\d+$</c>, anchored + compiled + 200ms
    /// timeout — DoS-safe even on adversarial inputs. Matches the pattern used
    /// by <c>WikidataCatalogProvider</c>.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex WikidataQidPattern = new(
        @"^Q\d+$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant
            | System.Text.RegularExpressions.RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    /// <summary>
    /// Assigns a Wikidata QID to this game. Used by the catalog seed promotion
    /// pipeline (or admin tooling) to wire a SharedGame to its Wikidata entity
    /// BEFORE the M8 cover enrichment orchestrator runs.
    /// Idempotent: returns silently when the supplied QID matches the current value.
    /// Issue #1823 Phase B.
    /// </summary>
    /// <param name="qid">The Wikidata Q-number (e.g. <c>"Q98056728"</c>). Must match <c>^Q\d+$</c>.</param>
    /// <param name="modifiedBy">The user / system actor performing the assignment.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="qid"/> is null/whitespace, fails the QID
    /// pattern, exceeds 32 chars, or <paramref name="modifiedBy"/> is <see cref="Guid.Empty"/>.
    /// </exception>
    public void AssignWikidataQid(string qid, Guid modifiedBy)
    {
        if (string.IsNullOrWhiteSpace(qid))
            throw new ArgumentException("WikidataQid cannot be empty.", nameof(qid));

        if (qid.Length > 32)
            throw new ArgumentException("WikidataQid cannot exceed 32 characters.", nameof(qid));

        if (!WikidataQidPattern.IsMatch(qid))
            throw new ArgumentException("WikidataQid must match ^Q\\d+$.", nameof(qid));

        if (modifiedBy == Guid.Empty)
            throw new ArgumentException("ModifiedBy cannot be empty.", nameof(modifiedBy));

        if (string.Equals(_wikidataQid, qid, StringComparison.Ordinal))
            return;

        _wikidataQid = qid;
        _modifiedBy = modifiedBy;
        _modifiedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Records the L2 Wikidata-sourced cover image after the M8 enrichment
    /// orchestrator successfully fetches + license-validates + WebP-encodes +
    /// uploads to R2. Updates all four cover columns atomically and stamps
    /// <c>WikidataQidLastVerifiedAt</c> for the M15 quarterly re-verification
    /// cron (ADR DEC-3i). Issue #1823 Phase B.
    /// </summary>
    /// <param name="r2Key">
    /// Deterministic R2 key WITHOUT the <c>.webp</c> suffix (e.g.
    /// <c>"covers/{gameId}/cover"</c>). The <c>CoverUrlResolver</c> appends the
    /// suffix when minting presigned URLs — see <c>CoverUrlResolver.cs:73-79</c>.
    /// </param>
    /// <param name="license">Whitelisted license identifier (e.g. <c>"CC BY-SA 4.0"</c>).</param>
    /// <param name="attribution">Optional plain-text Artist credit; <see langword="null"/> for CC0 / PD works.</param>
    /// <param name="sourceUrl">Canonical Wikidata entity URL used as the attribution back-link.</param>
    /// <param name="verifiedAt">UTC timestamp of the successful enrichment / re-verification.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="r2Key"/>, <paramref name="license"/>, or
    /// <paramref name="sourceUrl"/> are null/whitespace.
    /// </exception>
    /// <remarks>
    /// Treated as a non-audited background flag (consistent with
    /// <see cref="SetPdfCoverR2Key"/>): does NOT update <c>_modifiedAt</c> /
    /// <c>_modifiedBy</c>. The dedicated <c>WikidataQidLastVerifiedAt</c> column
    /// already records the enrichment timestamp — more informative than the
    /// generic modifiedAt and tied to the M15 quarterly re-verification cron.
    /// Avoids the half-audit anti-pattern where <c>_modifiedAt</c> would be
    /// fresh but <c>_modifiedBy</c> stale (no user actor on a system-automated
    /// pipeline).
    /// </remarks>
    public void SetWikidataCover(
        string r2Key,
        string license,
        string? attribution,
        string sourceUrl,
        DateTime verifiedAt)
    {
        if (string.IsNullOrWhiteSpace(r2Key))
            throw new ArgumentException("R2 key cannot be empty.", nameof(r2Key));

        if (string.IsNullOrWhiteSpace(license))
            throw new ArgumentException("License cannot be empty.", nameof(license));

        if (string.IsNullOrWhiteSpace(sourceUrl))
            throw new ArgumentException("Source URL cannot be empty.", nameof(sourceUrl));

        // #3615: unlike SetPdfCoverR2Key/SetBggCover this method has no idempotency guard — the
        // quarterly re-verification calls it with the SAME key just to refresh verifiedAt. Compare
        // before writing so a no-op re-verification does not throw away a perfectly valid crop.
        var coverImageChanged = !string.Equals(_wikidataCoverR2Key, r2Key, StringComparison.Ordinal);

        _wikidataCoverR2Key = r2Key;
        _wikidataCoverLicense = license;
        _wikidataCoverAttribution = string.IsNullOrWhiteSpace(attribution) ? null : attribution;
        _wikidataCoverSourceUrl = sourceUrl;
        _wikidataQidLastVerifiedAt = verifiedAt;

        if (coverImageChanged)
        {
            InvalidateCropsDerivedFrom(CoverAssignmentSource.Wikidata);
        }
    }

    /// <summary>
    /// Epic #3470 Slice 3a — pins an admin-supplied manual cover (fetched from a URL, re-encoded to
    /// WebP, uploaded to R2). Captures the attested license/attribution/source URL and the attester
    /// so the manual path carries its own copyright evidence (the caller MUST have validated the
    /// license against the whitelist and persisted the R2 object before calling this).
    /// </summary>
    /// <exception cref="ArgumentException">Any required field is empty, or attestedBy is empty.</exception>
    public void SetManualCover(
        string r2Key,
        string license,
        string? attribution,
        string sourceUrl,
        Guid attestedBy,
        DateTime attestedAt)
    {
        if (string.IsNullOrWhiteSpace(r2Key))
            throw new ArgumentException("R2 key cannot be empty.", nameof(r2Key));

        if (string.IsNullOrWhiteSpace(license))
            throw new ArgumentException("License cannot be empty.", nameof(license));

        if (string.IsNullOrWhiteSpace(sourceUrl))
            throw new ArgumentException("Source URL cannot be empty.", nameof(sourceUrl));

        if (attestedBy == Guid.Empty)
            throw new ArgumentException("AttestedBy cannot be empty.", nameof(attestedBy));

        // #3615: as in SetWikidataCover, compare before writing — a re-attestation that keeps the
        // same image must not discard a crop rendered from it.
        var coverImageChanged = !string.Equals(_manualCoverR2Key, r2Key, StringComparison.Ordinal);

        _manualCoverR2Key = r2Key;
        _manualCoverLicense = license;
        _manualCoverAttribution = string.IsNullOrWhiteSpace(attribution) ? null : attribution;
        _manualCoverSourceUrl = sourceUrl;
        _manualCoverAttestedBy = attestedBy;
        _manualCoverAttestedAt = attestedAt;

        if (coverImageChanged)
        {
            InvalidateCropsDerivedFrom(CoverAssignmentSource.Manual);
        }
    }

    /// <summary>
    /// Epic #3470 Slice 3a-3 / 3f — revokes the admin-set manual cover: clears the six manual
    /// cover / attestation fields AND drops any per-context assignment still pinned to the Manual
    /// source (so no phantom pin survives to auto-resurface a future manual cover). Returns
    /// <c>true</c> when anything was cleared, <c>false</c> when there was nothing to revoke — an
    /// idempotent no-op the caller turns into a 204 without persisting or evicting caches.
    /// </summary>
    /// <remarks>
    /// The handler persists the removed assignments via <c>ReconcileCoverAssignmentsAsync</c> and
    /// best-effort deletes each removed assignment's rendered crop object (<c>GeneratedR2Key</c>).
    /// Today <c>AssignCover</c> renders no crop for a Manual assignment, so there is nothing to
    /// delete yet — but removing the assignment row is still correct (a dangling Manual pin would
    /// otherwise silently re-apply the next manual cover to that context).
    /// </remarks>
    public bool RevokeManualCover()
    {
        var hadColumns = _manualCoverR2Key is not null
            || _manualCoverLicense is not null
            || _manualCoverAttribution is not null
            || _manualCoverSourceUrl is not null
            || _manualCoverAttestedBy is not null
            || _manualCoverAttestedAt is not null;

        var removedAssignments =
            _coverAssignments.RemoveAll(a => a.Source == CoverAssignmentSource.Manual) > 0;

        if (!hadColumns && !removedAssignments)
        {
            return false;
        }

        _manualCoverR2Key = null;
        _manualCoverLicense = null;
        _manualCoverAttribution = null;
        _manualCoverSourceUrl = null;
        _manualCoverAttestedBy = null;
        _manualCoverAttestedAt = null;
        return true;
    }

    /// <summary>
    /// Assigns a BGG ID to this game. Only allowed for Skeleton or Failed games.
    /// Enables subsequent BGG enrichment.
    /// </summary>
    public void AssignBggId(int bggId, Guid modifiedBy)
    {
        if (bggId <= 0)
            throw new ArgumentException("BggId must be a positive integer.", nameof(bggId));

        if (modifiedBy == Guid.Empty)
            throw new ArgumentException("ModifiedBy cannot be empty.", nameof(modifiedBy));

        if (_gameDataStatus != GameDataStatus.Skeleton && _gameDataStatus != GameDataStatus.Failed)
            throw new InvalidOperationException(
                $"Cannot assign BggId in {_gameDataStatus} state. Must be Skeleton or Failed.");

        _bggId = bggId;
        _modifiedBy = modifiedBy;
        _modifiedAt = DateTime.UtcNow;
    }

    #endregion

    /// <summary>
    /// Updates the game information.
    /// </summary>
    public void UpdateInfo(
        string title,
        int yearPublished,
        string description,
        int minPlayers,
        int maxPlayers,
        int playingTimeMinutes,
        int minAge,
        decimal? complexityRating,
        decimal? averageRating,
        string imageUrl,
        string thumbnailUrl,
        GameRules? rules,
        Guid modifiedBy)
    {
        // Validation
        ValidateTitle(title);
        ValidateYear(yearPublished);
        ValidateDescription(description);
        ValidatePlayers(minPlayers, maxPlayers);
        ValidatePlayingTime(playingTimeMinutes);
        ValidateMinAge(minAge);
        ValidateComplexityRating(complexityRating);
        ValidateAverageRating(averageRating);
        // #4090: optional on update; #5069: optional on Create too. EnrichFromBgg still requires them.
        ValidateOptionalImageUrl(imageUrl);
        ValidateOptionalThumbnailUrl(thumbnailUrl);

        if (modifiedBy == Guid.Empty)
            throw new ArgumentException("ModifiedBy cannot be empty", nameof(modifiedBy));

        _title = title;
        _yearPublished = yearPublished;
        _description = description;
        _minPlayers = minPlayers;
        _maxPlayers = maxPlayers;
        _playingTimeMinutes = playingTimeMinutes;
        _minAge = minAge;
        _complexityRating = complexityRating;
        _averageRating = averageRating;
        _imageUrl = imageUrl;
        _thumbnailUrl = thumbnailUrl;
        _rules = rules;
        _modifiedBy = modifiedBy;
        _modifiedAt = DateTime.UtcNow;

        AddDomainEvent(new SharedGameUpdatedEvent(_id, modifiedBy));
    }

    /// <summary>
    /// Submits the game for approval, transitioning from Draft to PendingApproval.
    /// Issue #2514: Approval workflow implementation
    /// </summary>
    /// <param name="submittedBy">The ID of the user submitting for approval</param>
    /// <exception cref="InvalidOperationException">Thrown when game is not in Draft status</exception>
    public void SubmitForApproval(Guid submittedBy)
    {
        if (_status != GameStatus.Draft)
            throw new InvalidOperationException($"Cannot submit game for approval in {_status} status. Only Draft games can be submitted.");

        if (_gameDataStatus < GameDataStatus.Enriched)
            throw new InvalidOperationException($"Cannot submit game for approval with GameDataStatus {_gameDataStatus}. Game must be at least Enriched.");

        if (submittedBy == Guid.Empty)
            throw new ArgumentException("SubmittedBy cannot be empty", nameof(submittedBy));

        _status = GameStatus.PendingApproval;
        _modifiedBy = submittedBy;
        _modifiedAt = DateTime.UtcNow;

        AddDomainEvent(new SharedGameSubmittedForApprovalEvent(_id, submittedBy));
    }

    /// <summary>
    /// Approves the publication, transitioning from PendingApproval to Published.
    /// Issue #2514: Approval workflow implementation
    /// </summary>
    /// <param name="approvedBy">The ID of the admin approving the publication</param>
    /// <exception cref="InvalidOperationException">Thrown when game is not in PendingApproval status</exception>
    public void ApprovePublication(Guid approvedBy)
    {
        if (_status != GameStatus.PendingApproval)
            throw new InvalidOperationException($"Cannot approve publication in {_status} status. Only PendingApproval games can be approved.");

        if (approvedBy == Guid.Empty)
            throw new ArgumentException("ApprovedBy cannot be empty", nameof(approvedBy));

        _status = GameStatus.Published;
        _modifiedBy = approvedBy;
        _modifiedAt = DateTime.UtcNow;

        AddDomainEvent(new SharedGamePublicationApprovedEvent(_id, approvedBy));
    }

    /// <summary>
    /// Quick-publishes the game, transitioning directly from Draft to Published.
    /// Only available for admin users who have both submit and approve permissions.
    /// Issue #250: Quick-publish endpoint for admin shared games
    /// </summary>
    /// <param name="publishedBy">The ID of the admin quick-publishing the game</param>
    /// <exception cref="InvalidOperationException">Thrown when game is not in Draft status</exception>
    public void QuickPublish(Guid publishedBy)
    {
        if (_status != GameStatus.Draft)
            throw new InvalidOperationException($"Cannot quick-publish game in {_status} status. Only Draft games can be quick-published.");

        if (publishedBy == Guid.Empty)
            throw new ArgumentException("PublishedBy cannot be empty", nameof(publishedBy));

        _status = GameStatus.Published;
        _modifiedBy = publishedBy;
        _modifiedAt = DateTime.UtcNow;

        AddDomainEvent(new SharedGameQuickPublishedEvent(_id, publishedBy));
    }

    /// <summary>
    /// Rejects the publication, transitioning from PendingApproval back to Draft.
    /// Issue #2514: Approval workflow implementation
    /// </summary>
    /// <param name="rejectedBy">The ID of the admin rejecting the publication</param>
    /// <param name="reason">The reason for rejection</param>
    /// <exception cref="InvalidOperationException">Thrown when game is not in PendingApproval status</exception>
    public void RejectPublication(Guid rejectedBy, string reason)
    {
        if (_status != GameStatus.PendingApproval)
            throw new InvalidOperationException($"Cannot reject publication in {_status} status. Only PendingApproval games can be rejected.");

        if (rejectedBy == Guid.Empty)
            throw new ArgumentException("RejectedBy cannot be empty", nameof(rejectedBy));

        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Rejection reason is required", nameof(reason));

        _status = GameStatus.Draft;
        _modifiedBy = rejectedBy;
        _modifiedAt = DateTime.UtcNow;

        AddDomainEvent(new SharedGamePublicationRejectedEvent(_id, rejectedBy, reason));
    }

    /// <summary>
    /// Archives the game, removing it from public view.
    /// </summary>
    /// <param name="archivedBy">The ID of the user archiving the game</param>
    /// <exception cref="InvalidOperationException">Thrown when game is already archived</exception>
    public void Archive(Guid archivedBy)
    {
        if (_status == GameStatus.Archived)
            throw new InvalidOperationException("Game is already archived");

        if (archivedBy == Guid.Empty)
            throw new ArgumentException("ArchivedBy cannot be empty", nameof(archivedBy));

        _status = GameStatus.Archived;
        _modifiedBy = archivedBy;
        _modifiedAt = DateTime.UtcNow;

        AddDomainEvent(new SharedGameArchivedEvent(_id, archivedBy));
    }

    /// <summary>
    /// Deletes the game by setting IsDeleted flag (soft delete).
    /// Only games in non-draft status can be deleted.
    /// </summary>
    /// <param name="deletedBy">The ID of the user deleting the game</param>
    /// <exception cref="ArgumentException">Thrown when deletedBy is empty</exception>
    public void Delete(Guid deletedBy)
    {
        if (deletedBy == Guid.Empty)
            throw new ArgumentException("DeletedBy cannot be empty", nameof(deletedBy));

        if (_isDeleted)
            throw new InvalidOperationException("Game is already deleted");

        _isDeleted = true;
        _modifiedBy = deletedBy;
        _modifiedAt = DateTime.UtcNow;

        AddDomainEvent(new SharedGameDeletedEvent(_id, deletedBy));
    }

    /// <summary>
    /// Adds a category to this game.
    /// </summary>
    /// <param name="name">The category name</param>
    /// <exception cref="ArgumentException">Thrown when name is null or whitespace</exception>
    public void AddCategory(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Category name is required", nameof(name));

        var slug = name.ToLowerInvariant().Replace(" ", "-");
        _categories.Add(GameCategory.Create(name, slug));
    }

    /// <summary>
    /// Adds a mechanic to this game.
    /// </summary>
    /// <param name="name">The mechanic name</param>
    /// <exception cref="ArgumentException">Thrown when name is null or whitespace</exception>
    public void AddMechanic(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Mechanic name is required", nameof(name));

        var slug = name.ToLowerInvariant().Replace(" ", "-");
        _mechanics.Add(GameMechanic.Create(name, slug));
    }

    /// <summary>
    /// Adds a designer to this game.
    /// </summary>
    /// <param name="name">The designer name</param>
    /// <exception cref="ArgumentException">Thrown when name is null or whitespace</exception>
    public void AddDesigner(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Designer name is required", nameof(name));

        _designers.Add(GameDesigner.Create(name));
    }

    /// <summary>
    /// Adds a publisher to this game.
    /// </summary>
    /// <param name="name">The publisher name</param>
    /// <exception cref="ArgumentException">Thrown when name is null or whitespace</exception>
    public void AddPublisher(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Publisher name is required", nameof(name));

        _publishers.Add(GamePublisher.Create(name));
    }

    /// <summary>
    /// Adds a FAQ to this game.
    /// </summary>
    /// <param name="faq">The FAQ to add</param>
    /// <exception cref="ArgumentNullException">Thrown when faq is null</exception>
    public void AddFaq(GameFaq faq)
    {
        ArgumentNullException.ThrowIfNull(faq);

        if (faq.SharedGameId != _id)
            throw new ArgumentException("FAQ does not belong to this game", nameof(faq));

        _faqs.Add(faq);
        AddDomainEvent(new GameFaqAddedEvent(_id, faq.Id, faq.Question));
    }

    /// <summary>
    /// Updates an existing FAQ in this game.
    /// </summary>
    /// <param name="faqId">The ID of the FAQ to update</param>
    /// <param name="question">The new question text</param>
    /// <param name="answer">The new answer text</param>
    /// <param name="order">The new display order</param>
    /// <exception cref="InvalidOperationException">Thrown when FAQ is not found</exception>
    public void UpdateFaq(Guid faqId, string question, string answer, int order)
    {
        if (faqId == Guid.Empty)
            throw new ArgumentException("FaqId cannot be empty", nameof(faqId));

        if (string.IsNullOrWhiteSpace(question))
            throw new ArgumentException("Question is required", nameof(question));

        if (question.Length > 500)
            throw new ArgumentException("Question cannot exceed 500 characters", nameof(question));

        if (string.IsNullOrWhiteSpace(answer))
            throw new ArgumentException("Answer is required", nameof(answer));

        if (order < 0)
            throw new ArgumentException("Order cannot be negative", nameof(order));

        var faq = _faqs.FirstOrDefault(f => f.Id == faqId);
        if (faq is null)
            throw new InvalidOperationException($"FAQ with ID {faqId} not found in this game");

        // Create updated FAQ (recreate with new values since entity is immutable)
        var updatedFaq = new GameFaq(faqId, _id, question, answer, order, faq.UpvoteCount, faq.CreatedAt, DateTime.UtcNow);

        // Remove old and add updated
        _faqs.Remove(faq);
        _faqs.Add(updatedFaq);
    }

    /// <summary>
    /// Removes an existing FAQ from this game.
    /// </summary>
    /// <param name="faqId">The ID of the FAQ to remove</param>
    /// <exception cref="InvalidOperationException">Thrown when FAQ is not found</exception>
    public void RemoveFaq(Guid faqId)
    {
        if (faqId == Guid.Empty)
            throw new ArgumentException("FaqId cannot be empty", nameof(faqId));

        var faq = _faqs.FirstOrDefault(f => f.Id == faqId);
        if (faq is null)
            throw new InvalidOperationException($"FAQ with ID {faqId} not found in this game");

        _faqs.Remove(faq);
    }

    /// <summary>
    /// Adds an erratum to this game.
    /// </summary>
    /// <param name="errata">The erratum to add</param>
    /// <exception cref="ArgumentNullException">Thrown when errata is null</exception>
    public void AddErrata(GameErrata errata)
    {
        ArgumentNullException.ThrowIfNull(errata);

        if (errata.SharedGameId != _id)
            throw new ArgumentException("Erratum does not belong to this game", nameof(errata));

        _erratas.Add(errata);
        AddDomainEvent(new GameErrataAddedEvent(_id, errata.Id, errata.Description));
    }

    /// <summary>
    /// Updates an existing erratum in this game.
    /// </summary>
    /// <param name="errataId">The ID of the erratum to update</param>
    /// <param name="description">The new description</param>
    /// <param name="pageReference">The new page reference</param>
    /// <param name="publishedDate">The new published date</param>
    /// <exception cref="InvalidOperationException">Thrown when erratum is not found</exception>
    public void UpdateErrata(Guid errataId, string description, string pageReference, DateTime publishedDate)
    {
        if (errataId == Guid.Empty)
            throw new ArgumentException("ErrataId cannot be empty", nameof(errataId));

        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Description is required", nameof(description));

        if (string.IsNullOrWhiteSpace(pageReference))
            throw new ArgumentException("PageReference is required", nameof(pageReference));

        if (pageReference.Length > 100)
            throw new ArgumentException("PageReference cannot exceed 100 characters", nameof(pageReference));

        if (publishedDate > DateTime.UtcNow)
            throw new ArgumentException("PublishedDate cannot be in the future", nameof(publishedDate));

        var errata = _erratas.FirstOrDefault(e => e.Id == errataId);
        if (errata is null)
            throw new InvalidOperationException($"Erratum with ID {errataId} not found in this game");

        // Create updated erratum (recreate with new values since entity is immutable)
        var updatedErrata = new GameErrata(errataId, _id, description, pageReference, publishedDate, errata.CreatedAt);

        // Remove old and add updated
        _erratas.Remove(errata);
        _erratas.Add(updatedErrata);
    }

    /// <summary>
    /// Removes an existing erratum from this game.
    /// </summary>
    /// <param name="errataId">The ID of the erratum to remove</param>
    /// <exception cref="InvalidOperationException">Thrown when erratum is not found</exception>
    public void RemoveErrata(Guid errataId)
    {
        if (errataId == Guid.Empty)
            throw new ArgumentException("ErrataId cannot be empty", nameof(errataId));

        var errata = _erratas.FirstOrDefault(e => e.Id == errataId);
        if (errata is null)
            throw new InvalidOperationException($"Erratum with ID {errataId} not found in this game");

        _erratas.Remove(errata);
    }

    /// <summary>
    /// Adds a quick question to this game.
    /// </summary>
    /// <param name="question">The quick question to add</param>
    /// <exception cref="ArgumentNullException">Thrown when question is null</exception>
    public void AddQuickQuestion(QuickQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);

        if (question.SharedGameId != _id)
            throw new ArgumentException("Quick question does not belong to this game", nameof(question));

        _quickQuestions.Add(question);
    }

    /// <summary>
    /// Removes a quick question from this game.
    /// </summary>
    /// <param name="questionId">The ID of the question to remove</param>
    /// <exception cref="InvalidOperationException">Thrown when question is not found</exception>
    public void RemoveQuickQuestion(Guid questionId)
    {
        if (questionId == Guid.Empty)
            throw new ArgumentException("QuestionId cannot be empty", nameof(questionId));

        var question = _quickQuestions.FirstOrDefault(q => q.Id == questionId);
        if (question is null)
            throw new InvalidOperationException($"Quick question with ID {questionId} not found in this game");

        _quickQuestions.Remove(question);
    }

    /// <summary>
    /// Replaces the AI-generated quick questions with a new set (used during AI regeneration).
    /// Questions written by an administrator (<c>IsGenerated == false</c>) are kept: regenerating
    /// must not throw away manual work (#4596).
    /// </summary>
    /// <param name="questions">The new questions to set</param>
    public void ReplaceQuickQuestions(IEnumerable<QuickQuestion> questions)
    {
        ArgumentNullException.ThrowIfNull(questions);

        _quickQuestions.RemoveAll(q => q.IsGenerated);
        _quickQuestions.AddRange(questions);
    }

    // Contributor Methods

    /// <summary>
    /// Adds a contributor to this shared game.
    /// If isPrimary is true, ensures no other primary contributor exists.
    /// </summary>
    /// <param name="userId">The ID of the user becoming a contributor.</param>
    /// <param name="isPrimary">Whether this is the primary (original) contributor.</param>
    /// <returns>The created Contributor entity.</returns>
    /// <exception cref="ArgumentException">Thrown when userId is empty.</exception>
    /// <exception cref="InvalidOperationException">Thrown when user is already a contributor or when trying to add a second primary contributor.</exception>
    public Contributor AddContributor(Guid userId, bool isPrimary)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty", nameof(userId));

        // Check if user is already a contributor
        if (_contributors.Any(c => c.UserId == userId))
            throw new InvalidOperationException($"User {userId} is already a contributor to this game");

        // Check if trying to add a second primary contributor
        if (isPrimary && _contributors.Any(c => c.IsPrimaryContributor))
            throw new InvalidOperationException("A primary contributor already exists for this game");

        var contributor = Contributor.Create(userId, _id, isPrimary);
        _contributors.Add(contributor);

        AddDomainEvent(new ContributorAddedEvent(
            contributor.Id,
            userId,
            _id,
            isPrimary));

        return contributor;
    }

    /// <summary>
    /// Adds a primary contributor with their initial submission record.
    /// Used when a share request is approved and the game is created.
    /// </summary>
    /// <param name="userId">The ID of the user becoming the primary contributor.</param>
    /// <param name="shareRequestId">The ID of the share request that created this game.</param>
    /// <param name="documentIds">Optional document IDs included in the initial submission.</param>
    /// <returns>The created Contributor entity with initial contribution record.</returns>
    /// <exception cref="ArgumentException">Thrown when userId or shareRequestId is empty.</exception>
    /// <exception cref="InvalidOperationException">Thrown when a primary contributor already exists.</exception>
    public Contributor AddPrimaryContributorWithInitialSubmission(
        Guid userId,
        Guid shareRequestId,
        IReadOnlyList<Guid>? documentIds = null)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty", nameof(userId));

        if (shareRequestId == Guid.Empty)
            throw new ArgumentException("ShareRequestId cannot be empty", nameof(shareRequestId));

        if (_contributors.Any(c => c.IsPrimaryContributor))
            throw new InvalidOperationException("A primary contributor already exists for this game");

        var contributor = Contributor.CreatePrimaryWithInitialSubmission(
            userId,
            _id,
            shareRequestId,
            documentIds);

        _contributors.Add(contributor);

        AddDomainEvent(new ContributorAddedEvent(
            contributor.Id,
            userId,
            _id,
            isPrimary: true));

        return contributor;
    }

    /// <summary>
    /// Gets the primary (original) contributor of this game.
    /// </summary>
    /// <returns>The primary contributor, or null if none exists.</returns>
    public Contributor? GetPrimaryContributor()
    {
        return _contributors.FirstOrDefault(c => c.IsPrimaryContributor);
    }

    /// <summary>
    /// Gets all contributors to this game.
    /// </summary>
    /// <returns>An enumerable of all contributors.</returns>
    public IEnumerable<Contributor> GetAllContributors()
    {
        return _contributors.AsEnumerable();
    }

    /// <summary>
    /// Gets a contributor by their user ID.
    /// </summary>
    /// <param name="userId">The user ID to search for.</param>
    /// <returns>The contributor, or null if not found.</returns>
    public Contributor? GetContributorByUserId(Guid userId)
    {
        return _contributors.FirstOrDefault(c => c.UserId == userId);
    }

    /// <summary>
    /// Gets the total number of contributors to this game.
    /// </summary>
    public int ContributorCount => _contributors.Count;

    /// <summary>
    /// Gets whether a user is a contributor to this game.
    /// </summary>
    /// <param name="userId">The user ID to check.</param>
    /// <returns>True if the user is a contributor, false otherwise.</returns>
    public bool IsContributor(Guid userId)
    {
        return _contributors.Any(c => c.UserId == userId);
    }

    // Issue #4138: LinkAgent / UnlinkAgent (Issue #4228) stood here, with no callers left — no
    // handler existed for LinkAgentToSharedGameCommand. AgentDefinitionId above stays read-only:
    // the session Hand view and the RAG readiness still read existing links, and their switch to
    // the single system agent belongs to ADR-095.

    // RAG Access Methods

    /// <summary>
    /// Sets whether RAG access to this game's knowledge base is public.
    /// When true, any user can access the game's RAG content without declaring ownership.
    /// When false, users must declare ownership to access RAG content.
    /// </summary>
    /// <param name="isPublic">True to make RAG access public, false to require ownership.</param>
    public void SetRagPublicAccess(bool isPublic)
    {
        _isRagPublic = isPublic;
        _modifiedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// #5305: sceglie a mano la tinta del gioco, oppure torna ad automatica con <c>null</c>. Una tinta
    /// scelta resta anche quando la copertina cambia.
    /// </summary>
    public void SetTintOverride(GameTint? tint)
    {
        // L'elenco è chiuso: un intero fuori elenco arriva fin qui (il JSON accetta i numeri per gli enum),
        // e il validator dei comandi senza risposta non gira nel pipeline (#5310). Lo ferma l'aggregato.
        if (tint is { } chosen && !Enum.IsDefined(chosen))
        {
            throw new Api.SharedKernel.Domain.Exceptions.ValidationException(
                nameof(tint), "Tint must be one of the eight game tints, or null for automatic.");
        }

        _tintOverride = tint;
        _modifiedAt = DateTime.UtcNow;
    }

    // Cover Assignment Methods (Epic #3470)

    /// <summary>
    /// Pins a cover source (and crop focal point) for a UI context, creating the
    /// assignment when the context has none or updating the existing one in place —
    /// there is at most one assignment per context (mirrors the DB unique
    /// constraint). Re-assigning invalidates any stale rendered crop; the render
    /// pipeline produces a fresh per-context WebP.
    /// </summary>
    /// <param name="context">The UI context to pin.</param>
    /// <param name="source">The cover source to pin for the context.</param>
    /// <param name="adminId">The admin/editor performing the assignment.</param>
    /// <param name="focalX">Crop focal point X in [0,1] (0.5 = center).</param>
    /// <param name="focalY">Crop focal point Y in [0,1] (0.5 = center).</param>
    /// <returns>The created or updated assignment.</returns>
    public GameCoverAssignment AssignCover(
        CoverContext context,
        CoverAssignmentSource source,
        Guid adminId,
        double focalX = 0.5,
        double focalY = 0.5)
    {
        var existing = _coverAssignments.FirstOrDefault(a => a.Context == context);
        if (existing is null)
        {
            var created = GameCoverAssignment.Create(_id, context, source, adminId, focalX, focalY);
            _coverAssignments.Add(created);
            return created;
        }

        // Idempotent upsert: a resave with the SAME source and focal is a true no-op —
        // skip it so a duplicate / retried submission doesn't wipe an already-rendered
        // crop (GeneratedR2Key) or bump the audit stamp. .Equals avoids the SonarAnalyzer
        // S1244 floating-point-equality trap (focal values are stored/compared verbatim,
        // never the result of arithmetic).
        if (existing.Source == source && existing.FocalX.Equals(focalX) && existing.FocalY.Equals(focalY))
        {
            return existing;
        }

        existing.ChangeSource(source, adminId);
        existing.SetFocalPoint(focalX, focalY, adminId);
        return existing;
    }

    /// <summary>
    /// Removes the cover assignment for a context, if any. The context then falls
    /// back to the resolver's implicit precedence.
    /// </summary>
    /// <returns><see langword="true"/> when an assignment was removed; otherwise <see langword="false"/>.</returns>
    public bool RemoveCoverAssignment(CoverContext context)
    {
        var existing = _coverAssignments.FirstOrDefault(a => a.Context == context);
        if (existing is null)
        {
            return false;
        }

        _coverAssignments.Remove(existing);
        return true;
    }

    /// <summary>
    /// Reconstitution hook for the repository: appends a persisted assignment to
    /// the aggregate WITHOUT re-running creation validation or raising events.
    /// </summary>
    internal void LoadCoverAssignment(GameCoverAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        _coverAssignments.Add(assignment);
    }

    /// <summary>
    /// Reconstitution hook for the repository (#4543): appends a persisted erratum to the
    /// aggregate WITHOUT re-running creation validation or raising <c>GameErrataAddedEvent</c>.
    /// </summary>
    internal void LoadErrata(GameErrata errata)
    {
        ArgumentNullException.ThrowIfNull(errata);
        _erratas.Add(errata);
    }

    /// <summary>
    /// Reconstitution hook for the repository (#4557): appends a persisted FAQ to the aggregate
    /// WITHOUT re-running creation validation or raising <c>GameFaqAddedEvent</c>.
    /// </summary>
    internal void LoadFaq(GameFaq faq)
    {
        ArgumentNullException.ThrowIfNull(faq);
        _faqs.Add(faq);
    }

    /// <summary>
    /// Reconstitution hook for the repository (#4596): appends a persisted quick question to the
    /// aggregate WITHOUT re-running creation validation. Unlike <see cref="AddQuickQuestion"/> it does
    /// not check the owner: the repository builds the row from the game's own collection.
    /// </summary>
    internal void LoadQuickQuestion(QuickQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        _quickQuestions.Add(question);
    }

    // Validation Methods

    private static void ValidateTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Title is required", nameof(title));

        if (title.Length > 500)
            throw new ArgumentException("Title cannot exceed 500 characters", nameof(title));
    }

    private static void ValidateYear(int year)
    {
        if (year <= 1900)
            throw new ArgumentException("Year must be greater than 1900", nameof(year));

        if (year > DateTime.UtcNow.Year + 1)
            throw new ArgumentException($"Year cannot exceed {DateTime.UtcNow.Year + 1}", nameof(year));
    }

    private static void ValidateDescription(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Description is required", nameof(description));
    }

    private static void ValidatePlayers(int minPlayers, int maxPlayers)
    {
        if (minPlayers <= 0)
            throw new ArgumentException("MinPlayers must be greater than 0", nameof(minPlayers));

        if (maxPlayers < minPlayers)
            throw new ArgumentException("MaxPlayers must be greater than or equal to MinPlayers", nameof(maxPlayers));
    }

    private static void ValidatePlayingTime(int playingTimeMinutes)
    {
        if (playingTimeMinutes <= 0)
            throw new ArgumentException("PlayingTime must be greater than 0", nameof(playingTimeMinutes));
    }

    private static void ValidateMinAge(int minAge)
    {
        if (minAge < 0)
            throw new ArgumentException("MinAge cannot be negative", nameof(minAge));
    }

    private static void ValidateComplexityRating(decimal? rating)
    {
        if (rating.HasValue && (rating.Value < 1.0m || rating.Value > 5.0m))
            throw new ArgumentException("ComplexityRating must be between 1.0 and 5.0", nameof(rating));
    }

    private static void ValidateAverageRating(decimal? rating)
    {
        if (rating.HasValue && (rating.Value < 1.0m || rating.Value > 10.0m))
            throw new ArgumentException("AverageRating must be between 1.0 and 10.0", nameof(rating));
    }

    // Required only by EnrichFromBgg since #5069 (EnrichFromBgg_WithEmptyImageUrl_ShouldThrowValidation).
    // Create takes the optional form below; the HTTP create validator still requires a value.
    private static void ValidateImageUrl(string imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            throw new ArgumentException("ImageUrl is required", nameof(imageUrl));

        ValidateOptionalImageUrl(imageUrl);
    }

    private static void ValidateThumbnailUrl(string thumbnailUrl)
    {
        if (string.IsNullOrWhiteSpace(thumbnailUrl))
            throw new ArgumentException("ThumbnailUrl is required", nameof(thumbnailUrl));

        ValidateOptionalThumbnailUrl(thumbnailUrl);
    }

    // #4090: on UPDATE empty is the normal state since the #2123 nullify migration — these columns
    // are a deprecation tombstone and MapToDomain coerces a null row value to "", so a game loaded
    // from a nullified row could not be saved at all and every admin save had to invent a URL.
    // Covers come from CoverUrlResolver, never from these columns.
    private static void ValidateOptionalImageUrl(string imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return;

        if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out _))
            throw new ArgumentException("ImageUrl must be a valid URL", nameof(imageUrl));
    }

    private static void ValidateOptionalThumbnailUrl(string thumbnailUrl)
    {
        if (string.IsNullOrWhiteSpace(thumbnailUrl))
            return;

        if (!Uri.TryCreate(thumbnailUrl, UriKind.Absolute, out _))
            throw new ArgumentException("ThumbnailUrl must be a valid URL", nameof(thumbnailUrl));
    }
}
