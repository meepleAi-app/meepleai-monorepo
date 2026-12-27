using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.SharedKernel.Domain.Covers;

namespace Api.BoundedContexts.SharedGameCatalog.Application;

/// <summary>
/// Data transfer object for delete request information.
/// </summary>
internal sealed record DeleteRequestDto(
    Guid Id,
    Guid SharedGameId,
    string GameTitle,
    Guid? RequestedBy, // #5515: null when the editor's account was deleted
    string Reason,
    DateTime CreatedAt);

/// <summary>
/// Data transfer object for shared game basic information.
/// Issue #593 (Wave A.3a): Extended with aggregate counts and flags for V2 /shared-games mockup.
/// New fields are defaulted to preserve backwards compatibility with existing callers that
/// don't need aggregates (e.g. internal admin queries, legacy API consumers).
///
/// Issue #2123 (BGG ToS compliance): <see cref="ImageUrl"/> and <see cref="ThumbnailUrl"/>
/// are tombstone fields — always emitted as empty string post-Phase A; FE consumers
/// MUST read <see cref="CoverUrl"/> instead (R2 presigned URL resolved server-side by
/// <c>CoverUrlResolver</c>). The fields are kept on the DTO for binary-compat with
/// external SDK consumers and will be removed in a follow-up PR after one release
/// cycle of deprecation telemetry.
/// </summary>
public sealed record SharedGameDto(
    Guid Id,
    int? BggId,
    string Title,
    int YearPublished,
    string Description,
    int MinPlayers,
    int MaxPlayers,
    int PlayingTimeMinutes,
    int MinAge,
    decimal? ComplexityRating,
    decimal? AverageRating,
#pragma warning disable S1133 // Removal scheduled after a deprecation telemetry window — see #2123 follow-up.
    [property: Obsolete("Issue #2123 — read CoverUrl instead. ImageUrl is now always empty post-Phase A nullify migration; the property is kept for binary backwards compat only.", error: false)]
    string ImageUrl,
    [property: Obsolete("Issue #2123 — read CoverUrl instead. ThumbnailUrl is now always empty post-Phase A nullify migration; the property is kept for binary backwards compat only.", error: false)]
    string ThumbnailUrl,
#pragma warning restore S1133
    GameStatus Status,
    DateTime CreatedAt,
    DateTime? ModifiedAt,
    bool IsRagPublic = false,
    bool HasKnowledgeBase = false,
    int ToolkitsCount = 0,
    int AgentsCount = 0,
    int KbsCount = 0,
    int NewThisWeekCount = 0,
    int ContributorsCount = 0,
    bool IsTopRated = false,
    bool IsNew = false,
    // Issue #1852 (Gap A): cover URL resolved via L4 → L2 priority; null when no cover available or storage unavailable.
    string? CoverUrl = null,
    // Issue #2339 (sub-PR 1/3): non-EN translations; null defaults treated as empty by FE consumers.
    // Enriched by GameTitleResolver in list query handlers; raw list handlers may emit null when
    // the resolver is not on the pipeline (e.g. admin endpoints that don't surface translations).
    IReadOnlyList<SharedGameTranslationDto>? Translations = null,
    // Issue #2055 Phase G AC-G6 / epic #3470 Slice 3b: license + attribution + source URL of the
    // WINNING cover source (Wikidata or admin-attested Manual), plain text (HTML-stripped by
    // AttributionTextExtractor per DEC-G6-1). Source-neutral by design — the value follows
    // whichever source won (CoverAttribution.ForWinningSource), never a fixed source. Null when
    // the winner carries no license (PDF/BGG/user) or none won. FE renders the credit only when
    // CoverLicense is non-null.
    string? CoverLicense = null,
    string? CoverAttribution = null,
    string? CoverSourceUrl = null,
    // Issue #3611 — punto focale del crop, in [0,1]. Deriva dall'assegnazione admin quando
    // esiste, altrimenti dall'euristica per sorgente (CoverUrlResolver.DefaultFocalFor).
    // Il FE lo traduce in object-position; assente dalle voci di cache pre-#3611, che si
    // deserializzano al centro e mantengono il comportamento precedente fino alla scadenza.
    double CoverFocalX = 0.5,
    double CoverFocalY = 0.5);

/// <summary>
/// Data transfer object for game rules.
/// </summary>
public sealed record GameRulesDto(
    string Content,
    string Language);

/// <summary>
/// Data transfer object for game FAQ.
/// Issue #2681: Added GameId, Upvotes, UpdatedAt for public API
/// </summary>
public sealed record GameFaqDto(
    Guid Id,
    Guid GameId,
    string Question,
    string Answer,
    int Order,
    int Upvotes,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

/// <summary>
/// Response DTO for paginated FAQ results.
/// Issue #2681: Public FAQs endpoints
/// </summary>
public sealed record GetGameFaqsResultDto(
    IReadOnlyCollection<GameFaqDto> Faqs,
    int TotalCount);

/// <summary>
/// Response DTO for upvote operation.
/// Issue #2681: Public FAQs endpoints
/// </summary>
public sealed record UpvoteFaqResultDto(
    Guid Id,
    int UpvoteCount);

/// <summary>
/// Data transfer object for game errata.
/// </summary>
public sealed record GameErrataDto(
    Guid Id,
    string Description,
    string PageReference,
    DateTime PublishedDate,
    DateTime CreatedAt);

/// <summary>
/// Data transfer object for game designer.
/// </summary>
public sealed record GameDesignerDto(
    Guid Id,
    string Name);

/// <summary>
/// Data transfer object for game publisher.
/// </summary>
public sealed record GamePublisherDto(
    Guid Id,
    string Name);

/// <summary>
/// Data transfer object for game category (simple).
/// </summary>
public sealed record GameCategorySimpleDto(
    Guid Id,
    string Name,
    string Slug);

/// <summary>
/// Data transfer object for game mechanic (simple).
/// </summary>
public sealed record GameMechanicSimpleDto(
    Guid Id,
    string Name,
    string Slug);

/// <summary>
/// Preview DTO for a published toolkit in SharedGameDetailDto (Issue #603, Wave A.4).
/// </summary>
/// <remarks>
/// #5323: the detail lists none today. The previews it carried were personal dashboards (<c>Toolkit</c>, #5144),
/// which have no publication state and stay their owners' (ADR-101), with the owner's id and a name that could be
/// the owner's address. Whether the published <c>GameToolkit</c>s take their place is #5330: an author, if any,
/// would be a field added on purpose, named through <c>PlayerDisplayNames.ForOthers</c>.
/// </remarks>
public sealed record PublishedToolkitPreviewDto(
    Guid Id,
    string Name,
    DateTime LastUpdatedAt);

/// <summary>
/// Preview DTO for a published agent definition linked to a SharedGame via Game intermediate.
/// Issue #603 (Wave A.4): nested in SharedGameDetailDto for /shared-games/[id] V2 mockup.
/// `InvocationCount` is the real popularity proxy from `AgentDefinition.InvocationCount`
/// (sourced from runtime telemetry). Owner/rating fields are deferred — `AgentDefinition`
/// has no `CreatedBy` column today, and rating system isn't implemented.
/// </summary>
public sealed record PublishedAgentPreviewDto(
    Guid Id,
    string Name,
    int InvocationCount,
    DateTime LastUpdatedAt);

/// <summary>
/// Preview DTO for an indexed knowledge-base document linked directly to a SharedGame.
/// Issue #603 (Wave A.4): nested in SharedGameDetailDto for /shared-games/[id] V2 mockup.
/// VectorDocument has direct SharedGameId FK (Issue #5185), no Game intermediate join.
/// `TotalChunks` is exposed as a coarse "size" indicator until PdfDocument metadata
/// (filename/title/page count) is wired through to KB queries.
/// </summary>
public sealed record PublishedKbPreviewDto(
    Guid Id,
    string Language,
    int TotalChunks,
    DateTime IndexedAt);

/// <summary>
/// Data transfer object for detailed shared game information.
/// Issue #2373 Phase 4: Extended with FAQs, Errata, Designers, Publishers, Categories, Mechanics.
/// Issue #603 (Wave A.4): Extended with published toolkits/agents/KB previews + aggregate
/// counts/flags for V2 /shared-games/[id] mockup. New fields are defaulted to preserve
/// backwards compatibility with existing callers (admin endpoints, legacy consumers).
/// </summary>
public sealed record SharedGameDetailDto(
    Guid Id,
    int? BggId,
    string Title,
    int YearPublished,
    string Description,
    int MinPlayers,
    int MaxPlayers,
    int PlayingTimeMinutes,
    int MinAge,
    decimal? ComplexityRating,
    decimal? AverageRating,
#pragma warning disable S1133 // Removal scheduled after a deprecation telemetry window — see #2123 follow-up.
    [property: Obsolete("Issue #2123 — read CoverUrl instead. ImageUrl is now always empty post-Phase A nullify migration; the property is kept for binary backwards compat only.", error: false)]
    string ImageUrl,
    [property: Obsolete("Issue #2123 — read CoverUrl instead. ThumbnailUrl is now always empty post-Phase A nullify migration; the property is kept for binary backwards compat only.", error: false)]
    string ThumbnailUrl,
#pragma warning restore S1133
    GameRulesDto? Rules,
    GameStatus Status,
    // #5515: null quando il gioco l'ha messo il sistema, o quando chi l'ha creato ha cancellato l'account.
    Guid? CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAt,
    DateTime? ModifiedAt,
    IReadOnlyList<GameFaqDto> Faqs,
    IReadOnlyList<GameErrataDto> Erratas,
    IReadOnlyList<GameDesignerDto> Designers,
    IReadOnlyList<GamePublisherDto> Publishers,
    IReadOnlyList<GameCategorySimpleDto> Categories,
    IReadOnlyList<GameMechanicSimpleDto> Mechanics,
    // === A.4 extension (defaulted) ===
    IReadOnlyList<PublishedToolkitPreviewDto>? Toolkits = null,
    IReadOnlyList<PublishedAgentPreviewDto>? Agents = null,
    IReadOnlyList<PublishedKbPreviewDto>? Kbs = null,
    int ToolkitsCount = 0,
    int AgentsCount = 0,
    int KbsCount = 0,
    int ContributorsCount = 0,
    bool HasKnowledgeBase = false,
    bool IsTopRated = false,
    bool IsNew = false,
    // Issue #1852 (Gap A): cover URL resolved via L4 → L2 priority; null when no cover available or storage unavailable.
    string? CoverUrl = null,
    // Issue #2055 Phase G AC-G6 / epic #3470 Slice 3b: license + attribution + source URL of the
    // WINNING cover source (Wikidata or admin-attested Manual), plain text (HTML-stripped by
    // AttributionTextExtractor per DEC-G6-1). Source-neutral by design — the value follows
    // whichever source won (CoverAttribution.ForWinningSource), never a fixed source. Null when
    // the winner carries no license (PDF/BGG/user) or none won. FE renders the credit only when
    // CoverLicense is non-null.
    string? CoverLicense = null,
    string? CoverAttribution = null,
    string? CoverSourceUrl = null,
    // Epic #3470 Slice 2d (AC-2): cover resolved for the Social (OpenGraph) context,
    // consumed by the FE OG meta (#3452). Falls through to the implicit precedence when
    // no Social override is pinned, so it is never worse than CoverUrl.
    string? SocialCoverUrl = null,
    // Issue #3611 — punto focale del crop, in [0,1]. Deriva dall'assegnazione admin quando
    // esiste, altrimenti dall'euristica per sorgente (CoverUrlResolver.DefaultFocalFor).
    // Il FE lo traduce in object-position; assente dalle voci di cache pre-#3611, che si
    // deserializzano al centro e mantengono il comportamento precedente fino alla scadenza.
    double CoverFocalX = 0.5,
    double CoverFocalY = 0.5,
    // #5305 (tappa 1 di #5297) — la tinta del gioco: scelta da un admin, altrimenti calcolata dalla
    // copertina della card, altrimenti Terracotta. Il client riceve solo il nome e non calcola niente.
    // Le voci di cache precedenti si deserializzano su Terracotta fino alla scadenza.
    GameTint Tint = GameTint.Terracotta,
    bool TintIsOverridden = false);

/// <summary>
/// Data transfer object for approval queue items.
/// Provides game info and approval metadata for admin review.
/// Issue #3533: Admin API Endpoints - Approval Queue Management
/// Issue #4199: Extended with user display name and email
/// #5515: <see cref="SubmittedBy"/>, <see cref="SubmittedByName"/> e <see cref="SubmittedByEmail"/> sono null quando il
/// gioco non ha un autore: l'ha messo il sistema, o chi l'ha proposto ha cancellato l'account. Il gioco resta in coda.
/// </summary>
public sealed record ApprovalQueueItemDto(
    Guid GameId,
    string Title,
    Guid? SubmittedBy,
    string? SubmittedByName,
    string? SubmittedByEmail,
    DateTime SubmittedAt,
    int DaysPending,
    int PdfCount);