using Api.BoundedContexts.SharedGameCatalog.Application.Commands.SetGameTint;
using Api.BoundedContexts.SharedGameCatalog.Application;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.AddRagToSharedGame;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.EnrichCatalogCoverBatch;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.RemoveRagFromSharedGame;
using Api.BoundedContexts.SharedGameCatalog.Application.DTOs;
using Api.BoundedContexts.SharedGameCatalog.Application.Queries;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.ReuploadBggCover;
using Api.BoundedContexts.SharedGameCatalog.Application.Queries.GetCoverGap;
using Api.BoundedContexts.SharedGameCatalog.Application.Queries.GetGameRagReadiness;
using Api.BoundedContexts.SharedGameCatalog.Application.Queries.ExportSharedGamesTracking;
using Api.BoundedContexts.SharedGameCatalog.Application.Queries.GetSeedingStatus;
using Api.BoundedContexts.SharedGameCatalog.Application.Queries.GetSharedGameDocuments;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.Extensions;
using Api.Middleware.Exceptions;
using Api.Models;
using Api.SharedKernel.Domain.Covers;
using Api.SharedKernel.Domain.Exceptions;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// Admin/Editor SharedGameCatalog management endpoints.
/// </summary>
internal static class SharedGameCatalogAdminEndpoints
{
#pragma warning disable MA0051 // Method is too long - endpoint registration methods are inherently long
    public static void Map(RouteGroupBuilder group)
    {
        // Get all shared games for admin management (Issue #2773)
        group.MapGet("/admin/shared-games", HandleListAllGames)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("ListAllSharedGames")
            .WithSummary("Get all shared games (Admin/Editor)")
            .WithDescription("Returns all shared games with optional status filter for admin management.")
            .Produces<PagedResult<SharedGameDto>>();

        // Create new shared game
        group.MapPost("/admin/shared-games", HandleCreateGame)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("CreateSharedGame")
            .WithSummary("Create new shared game (Admin/Editor)")
            .Produces<Guid>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        // Update existing shared game
        group.MapPut("/admin/shared-games/{id:guid}", HandleUpdateGame)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("UpdateSharedGame")
            .WithSummary("Update shared game (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Cover picker read shape: materialized source candidates + per-context assignments (epic #3470)
        group.MapGet("/admin/shared-games/{id:guid}/cover-candidates", HandleGetCoverCandidates)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("GetCoverCandidates")
            .WithSummary("Get cover source candidates for a game (Admin/Editor)")
            .WithDescription("Returns the materialized cover sources (each with a preview URL) and the current per-context cover assignments, feeding the admin cover picker.")
            .Produces<CoverCandidatesDto>()
            .Produces(StatusCodes.Status404NotFound);

        // Cover picker upsert: pin a source (+ focal point) for a UI context (epic #3470)
        group.MapPut("/admin/shared-games/{id:guid}/cover-assignments/{context}", HandleAssignCover)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("AssignCover")
            .WithSummary("Pin a cover source for a UI context (Admin/Editor)")
            .WithDescription("Upserts the per-context cover assignment for a game (at most one per context) and returns the persisted assignment.")
            .Produces<CoverAssignmentDto>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound);

        // #5305 (tappa 1 di #5297): la tinta del gioco, scelta a mano o di nuovo automatica (null).
        group.MapPut("/admin/shared-games/{id:guid}/tint", HandleSetGameTint)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("SetGameTint")
            .WithSummary("Choose the tint of a catalog game, or go back to automatic (Admin/Editor)")
            .WithDescription("Sets one of the eight game tints as the admin choice, which wins over the tint computed from the card cover; null goes back to automatic.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound);

        // Cover picker reset: remove a context's assignment → back to implicit precedence (epic #3470)
        group.MapDelete("/admin/shared-games/{id:guid}/cover-assignments/{context}", HandleRemoveCoverAssignment)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("RemoveCoverAssignment")
            .WithSummary("Reset a UI context's cover to implicit precedence (Admin/Editor)")
            .WithDescription("Removes the per-context cover assignment for a game; idempotent (no-op when absent).")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Manual cover from a URL (epic #3470 Slice 3a): admin supplies an HTTPS image URL + attested license.
        // #3590 Slice B — re-upload server-to-server della cover BGG per un gioco già a catalogo.
        // Path legittimo per ADR-059 §2, distinto dal campo manuale a URL libero qui sotto: NON
        // accetta un URL, la sorgente è l'immagine che BGG dichiara per il BggId del gioco.
        group.MapPost("/admin/shared-games/{id:guid}/bgg-cover", HandleReuploadBggCover)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("ReuploadBggCover")
            .WithSummary("Re-host the BGG cover for a catalog game (Admin/Editor)")
            .WithDescription("Downloads the image BoardGameGeek exposes for the game's BggId and re-hosts it in R2 (ADR-059 §2 server-to-server path). Takes no URL: the arbitrary-URL manual-cover field stays barred from geekdo hosts by the ADR-059 §5 deny-list.")
            .Produces<BggCoverResult>()
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/admin/shared-games/{id:guid}/manual-cover", HandleSetManualCover)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("SetManualCover")
            .WithSummary("Set a manual cover from a URL (Admin/Editor)")
            .WithDescription("Fetches an admin-supplied HTTPS image (SSRF-pinned, 10MB-capped), re-encodes to WebP, stores it in R2, and pins it as the game's manual cover with the attested (whitelisted) license.")
            .Produces<ManualCoverResult>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound);

        // #4413: a page of the game's own rulebook becomes its cover, at once (the user path,
        // propose-from-pdf, creates a request to approve instead).
        group.MapPost("/admin/shared-games/{id:guid}/pdf-cover", HandleSetPdfCoverFromPage)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("SetPdfCoverFromPage")
            .WithSummary("Set the game's cover from a page of its PDF (Admin/Editor)")
            .WithDescription("Renders the page of one of the game's PDFs, stores it in R2 and makes it the game's PDF cover. The PDF must be public (the cover is shown to everyone) and Ready: rendering writes the PDF row, which the processing still holds while it runs.")
            .Produces<SetPdfCoverFromPageResponse>()
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        // Revoke a manual cover (epic #3470 Slice 3a-3): clears the manual cover + attestation.
        group.MapDelete("/admin/shared-games/{id:guid}/manual-cover", HandleRevokeManualCover)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("RevokeManualCover")
            .WithSummary("Revoke a game's manual cover (Admin/Editor)")
            .WithDescription("Clears the manual cover columns + license attestation and best-effort deletes the R2 object. Idempotent: 204 whether or not a manual cover was set; 404 only if the game is missing.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Submit game for approval (Draft → PendingApproval) - Issue #2514
        group.MapPost("/admin/shared-games/{id:guid}/submit-for-approval", HandleSubmitForApproval)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("SubmitSharedGameForApproval")
            .WithSummary("Submit shared game for approval (Admin/Editor)")
            .WithDescription("Submits a draft game for admin approval. Transitions from Draft to PendingApproval status.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Approve publication (PendingApproval → Published) - Issue #2514
        group.MapPost("/admin/shared-games/{id:guid}/approve-publication", HandleApprovePublication)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("ApproveSharedGamePublication")
            .WithSummary("Approve game publication (Admin only)")
            .WithDescription("Approves a pending game for publication. Transitions from PendingApproval to Published status.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Quick-publish (Draft → Published directly) - Issue #250
        group.MapPost("/admin/shared-games/{id:guid}/quick-publish", HandleQuickPublish)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("QuickPublishSharedGame")
            .WithSummary("Quick-publish game directly from Draft to Published (Admin only)")
            .WithDescription("Combines submit and approve into a single operation. Only works for Draft games.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status400BadRequest);

        // Reject publication (PendingApproval → Draft) - Issue #2514
        group.MapPost("/admin/shared-games/{id:guid}/reject-publication", HandleRejectPublication)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("RejectSharedGamePublication")
            .WithSummary("Reject game publication (Admin only)")
            .WithDescription("Rejects a pending game and sends it back to Draft status with a reason.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Batch approve publications - Issue #3350
        group.MapPost("/admin/shared-games/batch-approve", HandleBatchApprovePublications)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("BatchApproveSharedGames")
            .WithSummary("Batch approve multiple games (Admin only)")
            .WithDescription("Approves multiple games for publication in a single transaction. Returns success/failure counts.")
            .Produces<BatchApproveGamesResponse>()
            .Produces(StatusCodes.Status400BadRequest);

        // Batch reject publications - Issue #3350
        group.MapPost("/admin/shared-games/batch-reject", HandleBatchRejectPublications)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("BatchRejectSharedGames")
            .WithSummary("Batch reject multiple games (Admin only)")
            .WithDescription("Rejects multiple games in a single transaction with a common reason. Returns success/failure counts.")
            .Produces<BatchRejectGamesResponse>()
            .Produces(StatusCodes.Status400BadRequest);

        // Get pending approval games - Issue #2514
        group.MapGet("/admin/shared-games/pending-approvals", HandleGetPendingApprovals)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("GetPendingApprovalGames")
            .WithSummary("Get games pending approval (Admin only)")
            .WithDescription("Returns all games in PendingApproval status awaiting admin review.")
            .Produces<PagedResult<SharedGameDto>>();

        // Get approval queue with filters - Issue #3533
        group.MapGet("/admin/shared-games/approval-queue", HandleGetApprovalQueue)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("GetApprovalQueue")
            .WithSummary("Get filtered approval queue (Admin only)")
            .WithDescription("Returns games pending approval with urgency, submitter, and PDF filters.")
            .Produces<IReadOnlyList<ApprovalQueueItemDto>>();

        // Approve document for RAG processing - Issue #3533
        group.MapPost("/admin/shared-games/{id:guid}/documents/{docId:guid}/approve", HandleApproveDocument)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("ApproveDocumentForRag")
            .WithSummary("Approve document for RAG processing (Admin only)")
            .WithDescription("Approves a document and triggers RAG embedding workflow.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Archive game (Published → Archived)
        group.MapPost("/admin/shared-games/{id:guid}/archive", HandleArchiveGame)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("ArchiveSharedGame")
            .WithSummary("Archive shared game (Admin only)")
            .Produces(StatusCodes.Status204NoContent);

        // Import game from BoardGameGeek
        group.MapPost("/admin/shared-games/import-bgg", HandleImportFromBgg)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("ImportGameFromBgg")
            .WithSummary("Import game from BoardGameGeek (Admin/Editor)")
            .Produces<Guid>(StatusCodes.Status201Created);

        // BGG Search - searches BoardGameGeek for games (autocomplete)
        group.MapGet("/admin/shared-games/bgg/search", HandleBggSearch)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("SearchBggGames")
            .WithSummary("Search BoardGameGeek for games (Admin/Editor)")
            .WithDescription("Search BGG API for board games by name. Used for autocomplete in add-from-BGG flow.")
            .Produces<List<BggSearchResultDto>>();

        // BGG Duplicate Check - check if game exists and return diff data
        group.MapGet("/admin/shared-games/bgg/check-duplicate/{bggId:int}", HandleCheckBggDuplicate)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("CheckBggDuplicate")
            .WithSummary("Check if BGG game already exists (Admin/Editor)")
            .WithDescription("Checks if a game with given BGG ID exists. Returns both existing game data and fresh BGG data for diff comparison.")
            .Produces<BggDuplicateCheckResult>();

        // Distinct metadata for autocomplete (categories, mechanics, designers, publishers)
        group.MapGet("/admin/shared-games/metadata/distinct", HandleGetDistinctMetadata)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetDistinctMetadata")
            .WithSummary("Get distinct categories, mechanics, designers, publishers (Admin/Editor)")
            .Produces<DistinctMetadataDto>();

        // Update existing game from BGG with selective field updates
        group.MapPut("/admin/shared-games/{id:guid}/update-from-bgg", HandleUpdateFromBgg)
            .RequireAuthorization("AdminOrEditorPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("UpdateGameFromBgg")
            .WithSummary("Update existing game from BGG data (Admin/Editor)")
            .WithDescription("Updates an existing game with fresh data from BGG. Supports selective field updates via fieldsToUpdate parameter.")
            .Produces<Guid>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        // Bulk import games
        group.MapPost("/admin/shared-games/bulk-import", HandleBulkImport)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("BulkImportGames")
            .WithSummary("Bulk import games (Admin only)")
            .Produces<BulkImportResultDto>();

        // Delete game (Admin direct delete, Editor creates request)
        group.MapDelete("/admin/shared-games/{id:guid}", HandleDeleteGame)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("DeleteSharedGame")
            .WithSummary("Delete shared game (Admin/Editor)")
            .WithDescription("Admin: deletes directly. Editor: creates delete request for admin approval.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<Guid>(StatusCodes.Status202Accepted); // Editor case returns requestId

        // Get pending delete requests (Admin only)
        group.MapGet("/admin/shared-games/pending-deletes", HandleGetPendingDeletes)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("GetPendingDeleteRequests")
            .WithSummary("Get pending delete requests (Admin only)")
            .Produces<PagedResult<DeleteRequestDto>>();

        // Approve delete request (Admin only)
        group.MapPost("/admin/shared-games/approve-delete/{requestId:guid}", HandleApproveDelete)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("ApproveDeleteRequest")
            .WithSummary("Approve delete request (Admin only)")
            .Produces(StatusCodes.Status204NoContent);

        // Reject delete request (Admin only)
        group.MapPost("/admin/shared-games/reject-delete/{requestId:guid}", HandleRejectDelete)
            .RequireAuthorization("AdminOnlyPolicy")
            .WithName("RejectDeleteRequest")
            .WithSummary("Reject delete request (Admin only)")
            .Produces(StatusCodes.Status204NoContent);

        // Quick Questions Management
        group.MapGet("/games/{id:guid}/quick-questions", HandleGetQuickQuestions)
            .WithName("GetQuickQuestions")
            .WithSummary("Get quick questions for game")
            .Produces<IReadOnlyCollection<QuickQuestionDto>>(StatusCodes.Status200OK);

        group.MapPost("/admin/shared-games/{id:guid}/quick-questions/generate", HandleGenerateQuickQuestions)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GenerateQuickQuestions")
            .WithSummary("Generate quick questions using AI (Admin/Editor)")
            .Produces<GenerateQuickQuestionsResultDto>(StatusCodes.Status201Created);

        group.MapPost("/admin/shared-games/{id:guid}/quick-questions", HandleAddManualQuickQuestion)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("AddManualQuickQuestion")
            .WithSummary("Manually add quick question (Admin/Editor)")
            .Produces<Guid>(StatusCodes.Status201Created);

        group.MapPut("/admin/quick-questions/{questionId:guid}", HandleUpdateQuickQuestion)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("UpdateQuickQuestion")
            .WithSummary("Update quick question (Admin/Editor)")
            .Produces<QuickQuestionDto>(StatusCodes.Status200OK);

        group.MapDelete("/admin/quick-questions/{questionId:guid}", HandleDeleteQuickQuestion)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("DeleteQuickQuestion")
            .WithSummary("Delete quick question (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent);

        // FAQ Management
        group.MapPost("/admin/shared-games/{id:guid}/faq", HandleAddFaq)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("AddGameFaq")
            .WithSummary("Add FAQ to game (Admin/Editor)")
            .Produces<Guid>(StatusCodes.Status201Created);

        group.MapPut("/admin/shared-games/{id:guid}/faq/{faqId:guid}", HandleUpdateFaq)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("UpdateGameFaq")
            .WithSummary("Update FAQ (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent);

        group.MapDelete("/admin/shared-games/{id:guid}/faq/{faqId:guid}", HandleDeleteFaq)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("DeleteGameFaq")
            .WithSummary("Delete FAQ (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent);

        // Errata Management
        group.MapPost("/admin/shared-games/{id:guid}/errata", HandleAddErrata)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("AddGameErrata")
            .WithSummary("Add errata to game (Admin/Editor)")
            .Produces<Guid>(StatusCodes.Status201Created);

        group.MapPut("/admin/shared-games/{id:guid}/errata/{errataId:guid}", HandleUpdateErrata)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("UpdateGameErrata")
            .WithSummary("Update errata (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent);

        group.MapDelete("/admin/shared-games/{id:guid}/errata/{errataId:guid}", HandleDeleteErrata)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("DeleteGameErrata")
            .WithSummary("Delete errata (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent);

        // Document Management (Issue #2391 Sprint 1)
        group.MapGet("/admin/shared-games/{id:guid}/documents", HandleGetDocuments)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetSharedGameDocuments")
            .WithSummary("Get all documents for a game (Admin/Editor)")
            .Produces<List<SharedGameDocumentDto>>();

        group.MapGet("/admin/shared-games/{id:guid}/documents/active", HandleGetActiveDocuments)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetActiveGameDocuments")
            .WithSummary("Get active documents for a game (Admin/Editor)")
            .Produces<List<SharedGameDocumentDto>>();

        // KB cards of a game (Issue #4925). #5104: removed by 5e87855474 the day it was added, while the query, its
        // handler and KbCardDto stayed and the admin game page kept calling it (404 on every visit).
        group.MapGet("/admin/shared-games/{id:guid}/kb-cards", HandleGetSharedGameKbCards)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetSharedGameKbCards")
            .WithSummary("Get vector KB cards for shared game (Admin/Editor)")
            .Produces<IReadOnlyList<KbCardDto>>();

        group.MapPost("/admin/shared-games/{id:guid}/documents", HandleAddDocument)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("AddGameDocument")
            .WithSummary("Add document to game (Admin/Editor)")
            .Produces<Guid>(StatusCodes.Status201Created);

        group.MapPost("/admin/shared-games/{id:guid}/documents/{documentId:guid}/set-active", HandleSetActiveDocument)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("SetActiveGameDocument")
            .WithSummary("Set document version as active (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent);

        group.MapDelete("/admin/shared-games/{id:guid}/documents/{documentId:guid}", HandleRemoveDocument)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("RemoveGameDocument")
            .WithSummary("Remove document from game (Admin/Editor)")
            .Produces(StatusCodes.Status204NoContent);

        group.MapDelete("/admin/shared-games/{id:guid}/documents/{documentId:guid}/full", HandleRemoveRagFromSharedGame)
            .RequireAuthorization("AdminPolicy")
            .WithName("RemoveRagFromSharedGame")
            .WithSummary("Remove document with full PDF cleanup (Admin only)")
            .WithDescription("Removes SharedGameDocument link and deletes PDF with cascade cleanup (VectorDoc, TextChunks, pgvector, blob).")
            .Produces(StatusCodes.Status204NoContent);

        // Game State Template Management (Issue #2400)
        group.MapGet("/admin/shared-games/{id:guid}/state-template", HandleGetActiveStateTemplate)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetActiveGameStateTemplate")
            .WithSummary("Get active game state template (Admin/Editor)")
            .WithDescription("Returns the currently active game state template for tracking game state. Returns null if no active template exists.")
            .Produces<GameStateTemplateDto>()
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/admin/shared-games/{id:guid}/state-template/versions", HandleGetStateTemplateVersions)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetGameStateTemplateVersions")
            .WithSummary("Get all game state template versions (Admin/Editor)")
            .WithDescription("Returns all versions of game state templates for a game, ordered by version descending.")
            .Produces<IReadOnlyList<GameStateTemplateDto>>();

        group.MapPost("/admin/shared-games/{id:guid}/state-template/generate", HandleGenerateStateTemplate)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GenerateGameStateTemplate")
            .WithSummary("Generate game state template using AI (Admin/Editor)")
            .WithDescription("Uses AI to analyze the game's rulebook and generate a JSON Schema for tracking game state. Requires an active rulebook document.")
            .Produces<GameStateTemplateDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest);

        group.MapPut("/admin/shared-games/{id:guid}/state-template/{templateId:guid}", HandleUpdateStateTemplate)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("UpdateGameStateTemplate")
            .WithSummary("Update game state template (Admin/Editor)")
            .WithDescription("Updates the JSON Schema of an existing template. Creates a new version.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/admin/shared-games/{id:guid}/state-template/{templateId:guid}/activate", HandleActivateStateTemplate)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("ActivateGameStateTemplate")
            .WithSummary("Activate game state template version (Admin/Editor)")
            .WithDescription("Sets the specified template version as active. Deactivates all other versions for this game.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // RAG Readiness aggregation (cross-BC: SharedGameCatalog + DocumentProcessing + KnowledgeBase)
        group.MapGet("/admin/shared-games/{id:guid}/rag-readiness", HandleGetGameRagReadiness)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetGameRagReadiness")
            .WithSummary("Get RAG readiness status for a shared game (Admin/Editor)")
            .WithDescription("Aggregates document processing status and agent linkage across bounded contexts to determine if a game is RAG-ready.")
            .Produces<GameRagReadinessDto>()
            .Produces(StatusCodes.Status404NotFound);

        // Issue #119: Per-SharedGame Document Overview (enriched with PDF processing status)
        group.MapGet("/admin/shared-games/{gameId:guid}/documents/overview", HandleGetSharedGameDocuments)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetSharedGameDocumentsOverview")
            .WithSummary("Get document overview for a shared game with PDF status (Admin/Editor)")
            .WithDescription("Returns all documents associated with a shared game, enriched with PDF processing status from the document processing context.")
            .Produces<GetSharedGameDocumentsResult>(StatusCodes.Status200OK);

        // Get seeding status for all games (lightweight DTO for admin seeding page)
        group.MapGet("/admin/shared-games/seeding-status", HandleGetSeedingStatus)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetSeedingStatus")
            .WithSummary("Get seeding/enrichment status for all games (Admin/Editor)")
            .Produces<List<SeedingGameDto>>();

        // #3590 — i giochi senza alcuna cover, con la causa per cui la pipeline cover-da-PDF non
        // li copre. La route costante non confligge con {id:guid}: il constraint disambigua.
        group.MapGet("/admin/shared-games/cover-gap", HandleGetCoverGap)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("GetCoverGap")
            .WithSummary("Get catalog games with no cover, grouped by cause (Admin/Editor)")
            .WithDescription("Cause: pdf_too_large, heuristic_rejected, no_source, other.")
            .Produces<PagedResult<CoverGapGameDto>>();

        // Export tracking spreadsheet (all shared games with progress status)
        group.MapGet("/admin/shared-games/tracking-export", HandleTrackingExport)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("ExportSharedGamesTracking")
            .WithSummary("Export shared games tracking spreadsheet (Admin/Editor)")
            .WithDescription("Downloads an Excel file with all shared games and their progress status (enrichment, PDF, RAG).")
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        // #4401: the PDF import wizard creates the game first (step 1), then uploads the rulebook for it.
        group.MapPost("/admin/shared-games/import-from-pdf/start", HandleStartGameImport)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("StartGameImportFromPdf")
            .WithSummary("Start a PDF import: create the draft game (Admin/Editor)")
            .WithDescription("Creates a draft skeleton game with the given title, so the wizard can upload the rulebook for it.")
            .Produces<StartGameImportResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        // Import game from PDF (wizard step 4)
        group.MapPost("/admin/shared-games/import-from-pdf", HandleImportGameFromPdf)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("ImportGameFromPdf")
            .WithSummary("Import shared game from PDF (Admin/Editor)")
            .WithDescription("Completes the draft game created by the start step with the reviewed metadata, and registers the uploaded PDF as its rulebook.")
            .Produces<ImportGameFromPdfResult>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        // Extract metadata from PDF by PdfDocumentId (wizard step 2)
        group.MapGet("/admin/shared-games/extract-metadata/{pdfId:guid}", HandleExtractMetadataByPdfId)
            .RequireAuthorization("AdminOrEditorPolicy")
            .WithName("ExtractGameMetadataFromPdfById")
            .WithSummary("Extract game metadata from uploaded PDF (Admin/Editor)")
            .WithDescription("Runs SmolDocling + LLM pipeline on an orphaned PDF to extract game metadata for wizard step 2.")
            .Produces<GameMetadataDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        // Issue #2123 Phase B — one-shot M8 batch enrichment for QID-populated games.
        // Run after the QID bootstrap script (scripts/bootstrap_wikidata_qid.py) seeded
        // SharedGame.WikidataQid for the catalog. Admin-only, rate-limited.
        group.MapPost("/admin/catalog/covers/enrich-batch", HandleEnrichCoversBatch)
            .RequireAuthorization("AdminOnlyPolicy")
            .RequireRateLimiting("SharedGamesAdmin")
            .WithName("EnrichCatalogCoversBatch")
            .WithSummary("Run M8 Wikidata cover enrichment for a batch of games (Admin only)")
            .WithDescription("Dispatches one EnrichCatalogCoverCommand per game id, sequentially honouring the Wikimedia 1 req/sec SPARQL rate limit. Cap: 200 ids per batch. Idempotent — re-running on an already-enriched game is a no-op via the ADR DEC-3i 90-day freshness window.")
            .Produces<EnrichCatalogCoverBatchResult>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }
#pragma warning restore MA0051

    // ========================================
    // ADMIN HANDLERS
    // ========================================

    private static async Task<IResult> HandleStartGameImport(
        [FromBody] StartGameImportRequest request,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var (authenticated, session, error) = context.TryGetActiveSession();
        if (!authenticated) return error!;

        var gameId = await mediator.Send(
            new StartGameImportCommand(request.Title, session!.Principal!.Subject.Id), ct).ConfigureAwait(false);
        return Results.Created($"/admin/shared-games/{gameId}", new StartGameImportResponse(gameId));
    }

    private static async Task<IResult> HandleImportGameFromPdf(
        [FromBody] ImportGameFromPdfRequest request,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var (authenticated, session, error) = context.TryGetActiveSession();
        if (!authenticated) return error!;

        var command = new ImportGameFromPdfCommand(
            GameId: request.GameId,
            Metadata: new ImportGameMetadataDto(
                request.Title,
                request.YearPublished,
                request.Description,
                request.MinPlayers,
                request.MaxPlayers,
                request.PlayingTimeMinutes,
                request.MinAge,
                request.Publishers,
                request.Designers,
                request.Categories,
                request.Mechanics
            ),
            PdfDocumentId: request.PdfDocumentId,
            CoverImageUrl: request.CoverImageUrl,
            RequestedBy: session!.Principal!.Subject.Id
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/admin/shared-games/{result.GameId}", result);
    }

    private static async Task<IResult> HandleExtractMetadataByPdfId(
        Guid pdfId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var (authenticated, session, error) = context.TryGetActiveSession();
        if (!authenticated) return error!;

        var query = new ExtractGameMetadataFromPdfByPdfIdQuery(pdfId, session!.Principal!.Subject.Id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleListAllGames(
        IMediator mediator,
        [FromQuery] string? status = null,
        [FromQuery] string? search = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] Guid? submittedBy = null,
        [FromQuery] Guid? categoryId = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        // Issue #3533: Parse status string to enum
        GameStatus? statusEnum = null;
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<GameStatus>(status, ignoreCase: true, out var parsedStatus))
        {
            statusEnum = parsedStatus;
        }

        var query = new GetFilteredSharedGamesQuery(statusEnum, search, pageNumber, pageSize, sortBy, submittedBy, categoryId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleCreateGame(
        CreateSharedGameRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        // Auth check (inline for now, policies handle authorization)
        // Get userId from claims (policies already verified Admin/Editor role)
        var userIdClaim = context.User.FindFirst("user_id")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }

        var command = new CreateSharedGameCommand(
            request.Title,
            request.YearPublished,
            request.Description,
            request.MinPlayers,
            request.MaxPlayers,
            request.PlayingTimeMinutes,
            request.MinAge,
            request.ComplexityRating,
            request.AverageRating,
            request.ImageUrl,
            request.ThumbnailUrl,
            request.Rules,
            userId,
            request.BggId,
            request.Categories,
            request.Mechanics,
            request.Designers,
            request.Publishers);

        var gameId = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/api/v1/shared-games/{gameId}", gameId);
    }

    private static async Task<IResult> HandleUpdateGame(
        Guid id,
        UpdateSharedGameRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var command = new UpdateSharedGameCommand(
            id,
            request.Title,
            request.YearPublished,
            request.Description,
            request.MinPlayers,
            request.MaxPlayers,
            request.PlayingTimeMinutes,
            request.MinAge,
            request.ComplexityRating,
            request.AverageRating,
            request.ImageUrl,
            request.ThumbnailUrl,
            request.Rules,
            session!.Principal!.Subject.Id,
            request.BggId,
            request.Categories,
            request.Mechanics,
            request.Designers,
            request.Publishers);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    // ========================================
    // APPROVAL WORKFLOW HANDLERS (Issue #2514)
    // ========================================

    private static async Task<IResult> HandleSubmitForApproval(
        Guid id,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var command = new SubmitSharedGameForApprovalCommand(id, session!.Principal!.Subject.Id);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleApprovePublication(
        Guid id,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        var command = new ApproveSharedGamePublicationCommand(id, session!.Principal!.Subject.Id);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleQuickPublish(
        Guid id,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        var command = new QuickPublishSharedGameCommand(id, session!.Principal!.Subject.Id);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (NotFoundException)
        {
            return Results.NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> HandleRejectPublication(
        Guid id,
        [FromBody] RejectPublicationRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        var command = new RejectSharedGamePublicationCommand(id, session!.Principal!.Subject.Id, request.Reason);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleGetPendingApprovals(
        IMediator mediator,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var query = new GetPendingApprovalGamesQuery(pageNumber, pageSize);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    // ========================================
    // BATCH APPROVAL HANDLERS (Issue #3350)
    // ========================================

    private static async Task<IResult> HandleBatchApprovePublications(
        [FromBody] BatchApproveGamesRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        if (request.GameIds == null || request.GameIds.Count == 0)
        {
            return Results.BadRequest(new { error = "At least one game ID is required" });
        }

        var command = new BatchApproveGamesCommand(
            request.GameIds,
            session!.Principal!.Subject.Id,
            request.Note);

        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        return Results.Ok(new BatchApproveGamesResponse(
            result.SuccessCount,
            result.FailureCount,
            result.Errors));
    }

    private static async Task<IResult> HandleBatchRejectPublications(
        [FromBody] BatchRejectGamesRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        if (request.GameIds == null || request.GameIds.Count == 0)
        {
            return Results.BadRequest(new { error = "At least one game ID is required" });
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return Results.BadRequest(new { error = "Rejection reason is required" });
        }

        var command = new BatchRejectGamesCommand(
            request.GameIds,
            session!.Principal!.Subject.Id,
            request.Reason);

        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        return Results.Ok(new BatchRejectGamesResponse(
            result.SuccessCount,
            result.FailureCount,
            result.Errors));
    }

    private static async Task<IResult> HandleArchiveGame(
        Guid id,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        var command = new ArchiveSharedGameCommand(id, session!.Principal!.Subject.Id);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleImportFromBgg(
        ImportFromBggRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        // Policies already verified Admin/Editor role - extract userId from claims
        var userIdClaim = context.User.FindFirst("user_id")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }

        var command = new ImportGameFromBggCommand(request.BggId, userId);
        var gameId = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/api/v1/shared-games/{gameId}", new { id = gameId });
    }

    private static async Task<IResult> HandleBulkImport(
        BulkImportRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        // Policies already verified Admin role - extract userId from claims
        var userIdClaim = context.User.FindFirst("user_id")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }

        var command = new BulkImportGamesCommand(request.Games, userId);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleBggSearch(
        IMediator mediator,
        [FromQuery] string query,
        [FromQuery] bool exact = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Results.BadRequest(new { error = "Search query is required" });
        }

        try
        {
            var searchQuery = new SearchBggGamesQuery(query, exact);
            var results = await mediator.Send(searchQuery, ct).ConfigureAwait(false);
            return Results.Ok(results);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Rate limit"))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }
    }

    private static async Task<IResult> HandleCheckBggDuplicate(
        int bggId,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new CheckBggDuplicateQuery(bggId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetDistinctMetadata(
        IMediator mediator,
        CancellationToken ct)
    {
        var result = await mediator.Send(new GetDistinctMetadataQuery(), ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    // Issue #3533: New handlers for admin approval workflow
    private static async Task<IResult> HandleGetCoverCandidates(
        Guid id,
        IMediator mediator,
        CancellationToken ct = default)
    {
        var result = await mediator.Send(new GetCoverCandidatesQuery(id), ct).ConfigureAwait(false);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> HandleAssignCover(
        Guid id,
        CoverContext context,
        AssignCoverRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var (authorized, session, error) = httpContext.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var command = new AssignCoverCommand(
            id, context, request.Source, session!.Principal!.Subject.Id, request.FocalX, request.FocalY);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleSetGameTint(
        Guid id,
        SetGameTintRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var (authorized, _, error) = httpContext.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        await mediator.Send(new SetGameTintCommand(id, request.Tint), ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleRemoveCoverAssignment(
        Guid id,
        CoverContext context,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var (authorized, session, error) = httpContext.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        await mediator.Send(new RemoveCoverAssignmentCommand(id, context, session!.Principal!.Subject.Id), ct)
            .ConfigureAwait(false);
        return Results.NoContent();
    }

    /// <summary>#3590 Slice B — re-upload della cover BGG. Solo IMediator: regola CQRS.</summary>
    private static async Task<IResult> HandleReuploadBggCover(
        Guid id,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var (authorized, session, error) = httpContext.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var result = await mediator
            .Send(new ReuploadBggCoverCommand(id, session!.Principal!.Subject.Id), ct)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleSetManualCover(
        Guid id,
        SetManualCoverRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var (authorized, session, error) = httpContext.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var command = new SetManualCoverCommand(
            id, request.SourceUrl, request.License, request.Attribution, session!.Principal!.Subject.Id);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleSetPdfCoverFromPage(
        Guid id,
        SetPdfCoverFromPageRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var (authorized, session, error) = httpContext.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var coverKey = await mediator.Send(
            new SetPdfCoverFromPageCommand(id, request.PdfDocumentId, request.PageNumber, session!.Principal!.Subject.Id),
            ct).ConfigureAwait(false);
        return Results.Ok(new SetPdfCoverFromPageResponse(coverKey));
    }

    private static async Task<IResult> HandleRevokeManualCover(
        Guid id,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct,
        [FromBody] RevokeManualCoverRequest? request = null)
    {
        var (authorized, session, error) = httpContext.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        // #3495 H6 — optional takedown reason (null when the caller sends no body) → audit event.
        await mediator.Send(
                new RevokeManualCoverCommand(id, session!.Principal!.Subject.Id, request?.Reason), ct)
            .ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleGetApprovalQueue(
        IMediator mediator,
        [FromQuery] bool? urgency = null,
        [FromQuery] Guid? submitter = null,
        [FromQuery] bool? hasPdfs = null,
        CancellationToken ct = default)
    {
        var query = new GetApprovalQueueQuery(urgency, submitter, hasPdfs);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleApproveDocument(
        Guid id,
        Guid docId,
        IMediator mediator,
        HttpContext context,
        [FromBody] ApproveDocumentRequest? request,
        CancellationToken ct)
    {
        // Extract approver userId from claims
        var userIdClaim = context.User.FindFirst("user_id")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (!Guid.TryParse(userIdClaim, out var approvedBy))
        {
            return Results.Unauthorized();
        }

        var command = new ApproveDocumentForRagProcessingCommand(docId, approvedBy, request?.Notes);
        await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleUpdateFromBgg(
        Guid id,
        [FromBody] UpdateFromBggRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var command = new UpdateSharedGameFromBggCommand(
            id,
            request.BggId,
            session!.Principal!.Subject.Id,
            request.FieldsToUpdate);

        try
        {
            var gameId = await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.Ok(gameId);
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleDeleteGame(
        Guid id,
        IMediator mediator,
        HttpContext context,
        [FromBody] DeleteGameRequest? request,
        CancellationToken ct)
    {
        // Get userId and role from claims (policies already verified Admin/Editor role)
        var userIdClaim = context.User.FindFirst("user_id")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }

        // Issue #2845/#HH: include SuperAdmin — a superadmin's role claim is
        // "SuperAdmin", so IsInRole("Admin") alone routed them to the Editor
        // "request delete" branch (202, no-op) instead of a direct delete.
        var isAdmin = context.User.IsAdmin();

        if (isAdmin)
        {
            // Admin: direct delete
            var command = new DeleteSharedGameCommand(id, userId);
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        else
        {
            // Editor: create delete request for admin approval
            var requestCommand = new RequestDeleteSharedGameCommand(
                id,
                userId,
                request?.Reason ?? "Delete requested");

            var requestId = await mediator.Send(requestCommand, ct).ConfigureAwait(false);
            return Results.Accepted($"/api/v1/admin/shared-games/pending-deletes", requestId);
        }
    }

    private static async Task<IResult> HandleGetPendingDeletes(
        IMediator mediator,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var query = new GetPendingDeleteRequestsQuery(pageNumber, pageSize);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleApproveDelete(
        Guid requestId,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        // Get userId from claims (policies already verified Admin role)
        var userIdClaim = context.User.FindFirst("user_id")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }
        var command = new ApproveDeleteRequestCommand(requestId, userId, Comment: null);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleRejectDelete(
        Guid requestId,
        [FromBody] RejectDeleteRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        // Get userId from claims (policies already verified Admin role)
        var userIdClaim = context.User.FindFirst("user_id")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }
        var command = new RejectDeleteRequestCommand(requestId, userId, request.Reason);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    // Quick Question Handlers
    private static async Task<IResult> HandleGetQuickQuestions(
        Guid id,
        IMediator mediator,
        CancellationToken ct = default)
    {
        var query = new GetQuickQuestionsQuery(id, ActiveOnly: true);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGenerateQuickQuestions(
        Guid id,
        IMediator mediator,
        CancellationToken ct = default)
    {
        var command = new GenerateQuickQuestionsCommand(id);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/games/{id}/quick-questions", result);
    }

    private static async Task<IResult> HandleAddManualQuickQuestion(
        Guid id,
        [FromBody] AddQuickQuestionRequest request,
        IMediator mediator,
        CancellationToken ct = default)
    {
        var command = new AddManualQuickQuestionCommand(id, request.Text, request.Emoji, request.Category, request.DisplayOrder);
        var questionId = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/admin/quick-questions/{questionId}", questionId);
    }

    private static async Task<IResult> HandleUpdateQuickQuestion(
        Guid questionId,
        [FromBody] UpdateQuickQuestionRequest request,
        IMediator mediator,
        CancellationToken ct = default)
    {
        var command = new UpdateQuickQuestionCommand(questionId, request.Text, request.Emoji, request.Category, request.DisplayOrder);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleDeleteQuickQuestion(
        Guid questionId,
        IMediator mediator,
        CancellationToken ct = default)
    {
        var command = new DeleteQuickQuestionCommand(questionId);
        await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    // FAQ Handlers
    private static async Task<IResult> HandleAddFaq(
        Guid id,
        [FromBody] AddFaqRequest request,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new AddGameFaqCommand(id, request.Question, request.Answer, request.Order);
        var faqId = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/api/v1/admin/shared-games/{id}/faq/{faqId}", faqId);
    }

    // #4543: il primo parametro deve chiamarsi come il segmento {id}. Chiamato `_`, il binding lo
    // cercava nella query e rispondeva 400 prima dell'handler. Vale per tutti gli handler di questo
    // file: lo controlla NoDuplicateRouteTests.EveryRouteParameter_IsBoundByAHandlerParameter.
    // #4557: il command lo porta, e una FAQ di un altro gioco risponde 404.
    private static async Task<IResult> HandleUpdateFaq(
        Guid id,
        Guid faqId,
        [FromBody] UpdateFaqRequest request,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new UpdateGameFaqCommand(id, faqId, request.Question, request.Answer, request.Order);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleDeleteFaq(
        Guid id,
        Guid faqId,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new DeleteGameFaqCommand(id, faqId);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    // Errata Handlers
    private static async Task<IResult> HandleAddErrata(
        Guid id,
        [FromBody] AddErrataRequest request,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new AddGameErrataCommand(id, request.Description, request.PageReference, request.PublishedDate);
        var errataId = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/api/v1/admin/shared-games/{id}/errata/{errataId}", errataId);
    }

    private static async Task<IResult> HandleUpdateErrata(
        Guid id,
        Guid errataId,
        [FromBody] UpdateErrataRequest request,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new UpdateGameErrataCommand(id, errataId, request.Description, request.PageReference, request.PublishedDate);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleDeleteErrata(
        Guid id,
        Guid errataId,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new DeleteGameErrataCommand(id, errataId);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    // ========================================
    // DOCUMENT HANDLERS (Issue #2391 Sprint 1)
    // ========================================

    private static async Task<IResult> HandleGetDocuments(
        Guid id,
        IMediator mediator,
        [FromQuery] SharedGameDocumentType? type,
        CancellationToken ct)
    {
        var query = new GetDocumentsBySharedGameQuery(id, type);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetActiveDocuments(
        Guid id,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new GetActiveDocumentsQuery(id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSharedGameKbCards(
        Guid id,
        [FromQuery] string? status,
        IMediator mediator,
        CancellationToken ct)
    {
        var result = await mediator.Send(new GetSharedGameKbCardsQuery(id, status), ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameRagReadiness(
        Guid id,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new GetGameRagReadinessQuery(id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// Issue #119: Get all documents for a shared game with PDF processing status.
    /// </summary>
    private static async Task<IResult> HandleGetSharedGameDocuments(
        Guid gameId,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new GetSharedGameDocumentsQuery(gameId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleAddDocument(
        Guid id,
        [FromBody] AddDocumentRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var command = new AddDocumentToSharedGameCommand(
            id,
            request.PdfDocumentId,
            request.DocumentType,
            request.Version,
            request.Tags,
            request.SetAsActive,
            session!.Principal!.Subject.Id);

        try
        {
            var documentId = await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/admin/shared-games/{id}/documents/{documentId}", documentId);
        }
        catch (InvalidOperationException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

#pragma warning disable S1172 // Unused method parameters - Route parameter for URL binding
    private static async Task<IResult> HandleSetActiveDocument(
        Guid id,
        Guid documentId,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new SetActiveDocumentVersionCommand(id, documentId);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleRemoveDocument(
        Guid id,
        Guid documentId,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new RemoveDocumentFromSharedGameCommand(id, documentId);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> HandleRemoveRagFromSharedGame(
        Guid id,
        Guid documentId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        var command = new RemoveRagFromSharedGameCommand(id, documentId, session!.Principal!.Subject.Id);
        await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.NoContent();
    }

#pragma warning restore S1172

    // ========================================
    // GAME STATE TEMPLATE HANDLERS (Issue #2400)
    // ========================================

    private static async Task<IResult> HandleGetActiveStateTemplate(
        Guid id,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new GetActiveGameStateTemplateQuery(id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return result is not null
            ? Results.Ok(result)
            : Results.NotFound();
    }

    private static async Task<IResult> HandleGetStateTemplateVersions(
        Guid id,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new GetGameStateTemplateVersionsQuery(id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGenerateStateTemplate(
        Guid id,
        [FromBody] GenerateStateTemplateRequest request,
        IMediator mediator,
        HttpContext context,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        var command = new GenerateGameStateTemplateCommand(
            id,
            request.Name,
            session!.Principal!.Subject.Id,
            request.SetAsActive);

        try
        {
            var result = await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/admin/shared-games/{id}/state-template/{result.Id}", result);
        }
        catch (InvalidOperationException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> HandleUpdateStateTemplate(
        Guid id,
        Guid templateId,
        [FromBody] UpdateStateTemplateRequest request,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new UpdateGameStateTemplateCommand(
            id,
            templateId,
            request.Name,
            request.SchemaJson,
            request.Version);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> HandleActivateStateTemplate(
        Guid id,
        Guid templateId,
        IMediator mediator,
        CancellationToken ct)
    {
        var command = new ActivateGameStateTemplateCommand(id, templateId);

        try
        {
            await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound();
        }
    }

    // ========================================
    // SEEDING STATUS HANDLER
    // ========================================

    private static async Task<IResult> HandleGetSeedingStatus(
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(
            new GetSeedingStatusQuery(),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>#3590 — i giochi senza cover, con la causa. Solo IMediator: regola CQRS.</summary>
    private static async Task<IResult> HandleGetCoverGap(
        IMediator mediator,
        [FromQuery] string? cause = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(
            new GetCoverGapQuery(pageNumber, pageSize, cause),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    // ========================================
    // TRACKING EXPORT HANDLER
    // ========================================

    private static async Task<IResult> HandleTrackingExport(
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var bytes = await mediator.Send(
            new ExportSharedGamesTrackingQuery(),
            cancellationToken).ConfigureAwait(false);

        var filename = $"SharedGames_Tracking_{DateTime.UtcNow:yyyy-MM-dd}.xlsx";
        return Results.File(
            bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            filename);
    }

    /// <summary>
    /// Issue #2123 Phase B — handler for the admin-only batch enrichment endpoint.
    /// Validates input via the standard MediatR validation pipeline (FluentValidation
    /// behaviour rejects empty / too-large / duplicate-id payloads with 400), then
    /// dispatches the batch command.
    /// </summary>
    private static async Task<IResult> HandleEnrichCoversBatch(
        [FromBody] EnrichCatalogCoverBatchRequest body,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var result = await mediator
            .Send(new EnrichCatalogCoverBatchCommand(body.GameIds ?? Array.Empty<Guid>()), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }
}

/// <summary>
/// Request body for <c>POST /admin/catalog/covers/enrich-batch</c> (issue #2123).
/// </summary>
internal sealed record EnrichCatalogCoverBatchRequest(IReadOnlyList<Guid>? GameIds);

/// <summary>
/// Request body for POST /admin/shared-games/{id}/pdf-cover (#4413). The page is 1-based.
/// </summary>
internal sealed record SetPdfCoverFromPageRequest(Guid PdfDocumentId, int PageNumber);

/// <summary>Response of POST /admin/shared-games/{id}/pdf-cover: the stored key of the new cover.</summary>
internal sealed record SetPdfCoverFromPageResponse(string CoverR2Key);

/// <summary>
/// Request body for POST /admin/shared-games/import-from-pdf/start (#4401).
/// </summary>
internal sealed record StartGameImportRequest(string Title);

/// <summary>
/// Response of POST /admin/shared-games/import-from-pdf/start: the draft game to upload the rulebook for.
/// </summary>
internal sealed record StartGameImportResponse(Guid GameId);

/// <summary>
/// Request body for POST /admin/shared-games/import-from-pdf
/// </summary>
internal sealed record ImportGameFromPdfRequest(
    Guid GameId,
    string Title,
    Guid PdfDocumentId,
    int? YearPublished = null,
    string? Description = null,
    int? MinPlayers = null,
    int? MaxPlayers = null,
    int? PlayingTimeMinutes = null,
    int? MinAge = null,
    string? CoverImageUrl = null,
    List<string>? Publishers = null,
    List<string>? Designers = null,
    List<string>? Categories = null,
    List<string>? Mechanics = null
);
