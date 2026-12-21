using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetPdfCleanupPreview;
using Api.Extensions;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Services;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Role = Api.SharedKernel.Domain.ValueObjects.Role;

namespace Api.Routing;

/// <summary>
/// PDF retrieval, lifecycle, and admin list endpoints.
/// Covers: list, text, download, delete, visibility, language, disclaimer, RAG active, reclassify, admin list.
/// </summary>
internal static class PdfRetrievalEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        MapRetrievalEndpoints(group);
        MapLifecycleEndpoints(group);
        MapAdminPdfListEndpoint(group); // Admin: List all PDFs with status
    }

    private static void MapRetrievalEndpoints(RouteGroupBuilder group)
    {
        MapPdfListEndpoint(group);
        MapPdfTextEndpoint(group);
        MapPdfPageTextEndpoint(group);
        MapPdfDownloadEndpoint(group);
    }

    private static void MapPdfListEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/games/{gameId:guid}/pdfs", HandleListPdfs)
        .RequireSession(); // Issue #1446: Automatic session validation
    }

    private static void MapPdfTextEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/pdfs/{pdfId:guid}/text", HandleGetPdfText)
        .RequireSession(); // Issue #1446: Automatic session validation
    }

    private static void MapPdfPageTextEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/pdfs/{pdfId:guid}/pages/{pageNumber:int}/text", HandleGetPageText)
            .RequireSession()
            .WithName("GetPdfPageText")
            .WithDescription("Get extracted text for a specific PDF page")
            .Produces<PdfPageTextDto>()
            .Produces(404);
    }

    private static void MapPdfDownloadEndpoint(RouteGroupBuilder group)
    {
        // BGAI-074: Download/view PDF file
        group.MapGet("/pdfs/{pdfId:guid}/download", HandleDownloadPdf)
        .RequireSession()
        .RequireAuthorization()
        .WithName("DownloadPdf");
    }

    private static void MapLifecycleEndpoints(RouteGroupBuilder group)
    {
        MapPdfDeletionEndpoints(group);
        MapPdfVisibilityEndpoints(group);
        MapPdfLanguageEndpoints(group);
        MapPdfCleanupPreviewEndpoint(group); // Issue #1529
    }

    /// <summary>
    /// Issue #1529: Cleanup preview — returns the blast radius of deleting a PDF
    /// (chunks, RAPTOR summaries, graph edges, source PDF file size) so the FE
    /// confirm-delete drawer can show "you are about to wipe N MB + M chunks".
    /// Authorization mirrors <c>HandleDeletePdf</c>: owner or admin only.
    /// </summary>
    private static void MapPdfCleanupPreviewEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/pdf/{pdfId:guid}/cleanup-preview", HandleGetPdfCleanupPreview)
            .RequireSession()
            .WithName("GetPdfCleanupPreview")
            .WithTags("PDF")
            .WithSummary("Preview the artifacts that would be removed by deleting this PDF")
            .WithDescription("Returns chunk count, RAPTOR summary count, graph edge count, and the PDF file size. Owner or admin only. Issue #1529.")
            .Produces(401)
            .Produces(403)
            .Produces(404);

        // #3447 slice: hi_res image-table regions for the viewer overlay (region-only, no VLM).
        group.MapGet("/pdf/{pdfId:guid}/image-regions", HandleGetImageRegions)
            .RequireSession()
            .WithName("GetPdfImageRegions")
            .WithTags("PDF")
            .WithSummary("Persisted hi_res Image/FigureCaption regions for the PDF (viewer overlay)")
            .Produces(401);
    }

    private static void MapPdfLanguageEndpoints(RouteGroupBuilder group)
    {
        // E5-2: Override detected language of a PDF document
        group.MapPut("/pdfs/{pdfId:guid}/language", HandleOverridePdfLanguage)
        .RequireSession()
        .RequireAuthorization()
        .WithName("OverridePdfLanguage");
    }

    private static void MapPdfDeletionEndpoints(RouteGroupBuilder group)
    {
        // SEC-02: Delete PDF with Row-Level Security
        group.MapDelete("/pdf/{pdfId:guid}", HandleDeletePdf)
        .RequireSession();
    }

    private static void MapPdfVisibilityEndpoints(RouteGroupBuilder group)
    {
        // Admin Wizard: Set PDF visibility in public library
        group.MapPatch("/pdfs/{pdfId:guid}/visibility", HandleSetPdfVisibility)
        .RequireSession()
        .RequireAuthorization()
        .WithName("SetPdfVisibility");

        // Issue #5446: Accept copyright disclaimer for a PDF
        group.MapPost("/documents/{pdfId:guid}/accept-disclaimer", HandleAcceptCopyrightDisclaimer)
        .RequireSession()
        .RequireAuthorization()
        .WithName("AcceptCopyrightDisclaimer");

        // Issue #5446: Toggle RAG active flag for a PDF
        group.MapPatch("/documents/{pdfId:guid}/active", HandleSetActiveForRag)
        .RequireSession()
        .RequireAuthorization()
        .WithName("SetActiveForRag");

        // Issue #5447: Reclassify document (category, base document, version label)
        // Issue #3222: admin-only (was any authenticated user) — reclassify can re-parent
        // BaseDocumentId across documents owned by other users.
        group.MapPatch("/documents/{pdfId:guid}/classify", HandleReclassifyDocument)
        .RequireAdminSession()
        .WithName("ReclassifyDocument");
    }

    private static void MapAdminPdfListEndpoint(RouteGroupBuilder group)
    {
        // Admin: List all PDFs with processing status
        group.MapGet("/admin/pdfs", HandleGetAllPdfs)
            .RequireSession()
            .WithName("GetAllPdfs")
            .WithSummary("Get all PDF documents (admin-only)")
            .WithDescription("Returns list of all PDFs with processing status, game association, and chunk counts.");
    }

    // #4348: chi chiede, perché i PDF di un gioco privato li vede solo il proprietario.
    // #5281: e se è un admin, perché l'elenco dà i PDF che chi chiede può scaricare (ADR-101 §10).
    private static async Task<IResult> HandleListPdfs(Guid gameId, HttpContext context, IMediator mediator, CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        bool isAdmin = session!.RequireRole(UserRole.Admin).IsAuthorized;
        var pdfs = await mediator.Send(
            new GetPdfDocumentsByGameQuery(gameId, session!.Principal!.Subject.Id, isAdmin), ct).ConfigureAwait(false);
        return Results.Json(new { pdfs });
    }

    private static async Task<IResult> HandleGetPdfText(Guid pdfId, HttpContext context, IMediator mediator, CancellationToken ct)
    {
        // Issue #3222: pass the caller's id + admin flag so the handler can enforce
        // owner-or-shared-game access (admins bypass).
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;
        bool isAdmin = session!.RequireRole(UserRole.Admin).IsAuthorized;

        var pdf = await mediator.Send(new GetPdfTextQuery(pdfId, userId, isAdmin), ct).ConfigureAwait(false);

        if (pdf == null)
        {
            return Results.NotFound(new { error = "PDF not found" });
        }

        return Results.Json(pdf);
    }

    // #3447 slice: owner-or-shared-game scoping (mirror HandleGetPdfText #3222); admins bypass.
    // The handler returns an empty list (no existence leak) for missing/unauthorized PDFs.
    private static async Task<IResult> HandleGetImageRegions(Guid pdfId, HttpContext context, IMediator mediator, CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;
        bool isAdmin = session!.RequireRole(UserRole.Admin).IsAuthorized;

        var regions = await mediator.Send(new GetPdfImageRegionsQuery(pdfId, userId, isAdmin), ct).ConfigureAwait(false);
        return Results.Json(new { regions });
    }

    private static async Task<IResult> HandleGetPageText(
        Guid pdfId,
        int pageNumber,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;
        bool isAdmin = session!.RequireRole(UserRole.Admin).IsAuthorized;

        var result = await mediator.Send(
            new GetPdfPageTextQuery(pdfId, pageNumber, userId, isAdmin), ct).ConfigureAwait(false);

        return Results.Json(result);
    }

    private static async Task<IResult> HandleDownloadPdf(Guid pdfId, HttpContext context, IMediator mediator, ILogger<Program> logger, CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;
        bool isAdmin = session!.RequireRole(UserRole.Admin).IsAuthorized;

        // DDD Migration Phase 4: Use DownloadPdfQuery via IMediator
        var query = new DownloadPdfQuery(
            PdfId: pdfId,
            UserId: userId,
            IsAdmin: isAdmin
        );

        PdfDownloadResult? result;
        try
        {
            result = await mediator.Send(query, ct).ConfigureAwait(false);
        }
        catch (AccessDeniedException ex)
        {
            logger.LogWarning(ex, "Access denied for user {UserId} to download PDF {PdfId}", userId, pdfId);
            return Results.Forbid();
        }

        if (result == null)
        {
            logger.LogWarning("PDF {PdfId} not found for download", pdfId);
            return Results.NotFound(new { error = "PDF not found or file not in storage" });
        }

        logger.LogInformation("User {UserId} downloading PDF {PdfId}", userId, pdfId);

        return Results.Stream(
            result.FileStream,
            contentType: result.ContentType,
            fileDownloadName: result.FileName,
            enableRangeProcessing: true);
    }

    private static async Task<IResult> HandleDeletePdf(
        Guid pdfId,
        HttpContext context,
        AuditService auditService,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var pdf = await mediator.Send(new GetPdfOwnershipQuery(pdfId), ct).ConfigureAwait(false);

        if (pdf == null)
        {
            return Results.NotFound(new { error = "PDF not found" });
        }

        if (!CheckPdfAuthorization(session.Principal!.Subject, pdf))
        {
            await LogPdfAccessDeniedAsync(auditService, session.Principal!.Subject.Id.ToString(), "DELETE", pdfId.ToString(), session.Principal!.EffectiveActor.Role ?? "Unknown", pdf.UploadedByUserId, ct).ConfigureAwait(false);

            logger.LogWarning("User {UserId} with role {Role} denied access to delete PDF {PdfId} (owner: {OwnerId})",
                session.Principal!.Subject.Id, session.Principal!.EffectiveActor.Role, pdfId, pdf.UploadedByUserId);

            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var result = await mediator.Send(new DeletePdfCommand(pdfId.ToString()), ct).ConfigureAwait(false);

        if (!result.Success)
        {
            logger.LogError("Failed to delete PDF {PdfId}: {Error}", pdfId, result.Message);
            return Results.BadRequest(new { error = result.Message });
        }

        // #4627: a PDF another game still uses is not deleted (#2949), and the answer must not read as if it were. The
        // game it belongs to lets go of it ("unlinked"), or there was nothing left to unlink ("kept"): 200 with the
        // outcome, and an audit entry that says what happened. 204 stays for the PDF that is really gone.
        if (result.Outcome != PdfDeleteOutcome.Deleted)
        {
            var unlinked = result.Outcome == PdfDeleteOutcome.Unlinked;
            logger.LogInformation(
                "User {UserId} asked to delete PDF {PdfId}: {Outcome}",
                session.Principal!.Subject.Id, pdfId, result.Outcome);

            await auditService.LogAsync(
                session.Principal!.Subject.Id.ToString(),
                unlinked ? "UNLINK" : "DELETE",
                "PdfDocument",
                pdfId.ToString(),
                unlinked ? "Success" : "Skipped",
                unlinked
                    ? $"PDF unlinked from its game by user with role: {session.Principal!.EffectiveActor.Role}; the file stays because other games use it"
                    : $"PDF kept on request of user with role: {session.Principal!.EffectiveActor.Role}; other games use it and the game has no link left to remove",
                null,
                null,
                ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                outcome = unlinked ? "unlinked" : "kept",
                message = result.Message,
                pdfId,
            });
        }

        logger.LogInformation("User {UserId} deleted PDF {PdfId}", session.Principal!.Subject.Id, pdfId);

        await auditService.LogAsync(
            session.Principal!.Subject.Id.ToString(),
            "DELETE",
            "PdfDocument",
            pdfId.ToString(),
            "Success",
            $"PDF deleted successfully by user with role: {session.Principal!.EffectiveActor.Role}",
            null,
            null,
            ct).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<IResult> HandleSetPdfVisibility(
        Guid pdfId,
        HttpContext context,
        [FromBody] SetPdfVisibilityRequest request,
        IMediator mediator,
        AuditService auditService,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        var pdf = await mediator.Send(new GetPdfOwnershipQuery(pdfId), ct).ConfigureAwait(false);

        if (pdf == null)
        {
            return Results.NotFound(new { error = "PDF not found" });
        }

        if (!CheckPdfAuthorization(session.Principal!.Subject, pdf))
        {
            await LogPdfAccessDeniedAsync(auditService, userId.ToString(), "change visibility of", pdfId.ToString(), session.Principal!.EffectiveActor.Role ?? "Unknown", pdf.UploadedByUserId, ct).ConfigureAwait(false);

            logger.LogWarning("User {UserId} denied access to change visibility of PDF {PdfId} (owner: {OwnerId})",
                userId, pdfId, pdf.UploadedByUserId);

            return Results.Forbid();
        }

        var result = await mediator.Send(
            new SetPdfVisibilityCommand(pdfId, request.IsPublic, session.Principal!.Subject.Role), ct).ConfigureAwait(false);

        if (!result.Success)
        {
            logger.LogWarning("Failed to set visibility for PDF {PdfId}: {Error}", pdfId, result.Message);
            return Results.BadRequest(new { error = result.Message });
        }

        logger.LogInformation("User {UserId} set PDF {PdfId} visibility to {IsPublic}", userId, pdfId, request.IsPublic);

        await auditService.LogAsync(
            userId.ToString(),
            "UPDATE_VISIBILITY",
            "PdfDocument",
            pdfId.ToString(),
            "Success",
            $"PDF visibility changed to {(request.IsPublic ? "public" : "private")} by user with role: {session!.Principal!.EffectiveActor.Role}",
            null,
            null,
            ct).ConfigureAwait(false);

        return Results.Ok(new { success = true, message = result.Message, isPublic = request.IsPublic });
    }

    /// <summary>
    /// Issue #5446: Accept copyright disclaimer for a PDF document.
    /// </summary>
    private static async Task<IResult> HandleAcceptCopyrightDisclaimer(
        Guid pdfId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        var result = await mediator.Send(new AcceptCopyrightDisclaimerCommand(userId, pdfId), ct).ConfigureAwait(false);

        return Results.Ok(new { success = result.Success, message = result.Message });
    }

    /// <summary>
    /// Issue #5446: Toggle RAG active flag for a PDF document.
    /// Issue #3222: owner-or-admin only (mirror HandleSetPdfVisibility); the RAG-active flag is a
    /// shared document-level field, so an arbitrary authenticated user must not toggle it.
    /// </summary>
    private static async Task<IResult> HandleSetActiveForRag(
        Guid pdfId,
        HttpContext context,
        [FromBody] SetActiveForRagRequest request,
        IMediator mediator,
        AuditService auditService,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        var pdf = await mediator.Send(new GetPdfOwnershipQuery(pdfId), ct).ConfigureAwait(false);

        if (pdf == null)
        {
            return Results.NotFound(new { error = "PDF not found" });
        }

        if (!CheckPdfAuthorization(session.Principal!.Subject, pdf))
        {
            await LogPdfAccessDeniedAsync(auditService, userId.ToString(), "change RAG-active flag of", pdfId.ToString(), session.Principal!.EffectiveActor.Role ?? "Unknown", pdf.UploadedByUserId, ct).ConfigureAwait(false);

            logger.LogWarning("User {UserId} denied access to change RAG-active flag of PDF {PdfId} (owner: {OwnerId})",
                userId, pdfId, pdf.UploadedByUserId);

            return Results.Forbid();
        }

        var result = await mediator.Send(new SetActiveForRagCommand(pdfId, request.IsActive, session.Principal!.Subject.Role), ct).ConfigureAwait(false);

        if (!result.Success)
        {
            return Results.NotFound(new { error = result.Message });
        }

        return Results.Ok(new { success = true, message = result.Message, isActive = request.IsActive });
    }

    private static async Task<IResult> HandleReclassifyDocument(
        Guid pdfId,
        [FromBody] ReclassifyDocumentRequest request,
        IMediator mediator,
        CancellationToken ct)
    {
        var result = await mediator.Send(
            new ReclassifyDocumentCommand(pdfId, request.Category, request.BaseDocumentId, request.VersionLabel), ct)
            .ConfigureAwait(false);

        if (!result.Success)
        {
            return Results.NotFound(new { error = result.Message });
        }

        return Results.Ok(new { success = true, message = result.Message, pdfId = result.PdfId });
    }

    private static async Task<IResult> HandleGetAllPdfs(
        HttpContext context,
        IMediator mediator,
        [FromQuery] string? status,
        [FromQuery] string? state,
        [FromQuery] long? minSizeBytes,
        [FromQuery] long? maxSizeBytes,
        [FromQuery] DateTime? uploadedAfter,
        [FromQuery] DateTime? uploadedBefore,
        [FromQuery] Guid? gameId,
        [FromQuery] string? sortBy,
        [FromQuery] string? sortOrder,
        [FromQuery] int pageSize = 50,
        [FromQuery] int page = 1,
        CancellationToken ct = default)
    {
        var (authorized, _, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        var query = new GetAllPdfsQuery(
            Status: status,
            State: state,
            MinSizeBytes: minSizeBytes,
            MaxSizeBytes: maxSizeBytes,
            UploadedAfter: uploadedAfter,
            UploadedBefore: uploadedBefore,
            GameId: gameId,
            SortBy: sortBy,
            SortOrder: sortOrder,
            PageSize: pageSize,
            Page: page
        );
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// E5-2: Override detected language of a PDF document.
    /// </summary>
    private static async Task<IResult> HandleOverridePdfLanguage(
        Guid pdfId,
        [FromBody] OverridePdfLanguageRequest request,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        await mediator.Send(new OverridePdfLanguageCommand(pdfId, request.LanguageCode), ct).ConfigureAwait(false);

        logger.LogInformation("PDF {PdfId} language override set to {LanguageCode}", pdfId, request.LanguageCode ?? "(cleared)");

        return Results.Ok(new { success = true, languageCode = request.LanguageCode });
    }

    /// <summary>
    /// Issue #1529 handler — owner-or-admin check via <see cref="GetPdfOwnershipQuery"/>,
    /// then dispatches <see cref="GetPdfCleanupPreviewQuery"/> via MediatR.
    /// Returns 404 when the PDF does not exist (also when the caller is not authorized,
    /// to avoid leaking existence). Returns 403 when found but caller is not owner/admin.
    /// </summary>
    private static async Task<IResult> HandleGetPdfCleanupPreview(
        Guid pdfId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        var pdf = await mediator.Send(new GetPdfOwnershipQuery(pdfId), ct).ConfigureAwait(false);
        if (pdf is null)
        {
            return Results.NotFound(new { error = "PDF not found" });
        }

        if (!CheckPdfAuthorization(session.Principal!.Subject, pdf))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var result = await mediator.Send(new GetPdfCleanupPreviewQuery(pdfId), ct).ConfigureAwait(false);
        if (result is null)
        {
            // Race: PDF was deleted between the ownership query and the preview query.
            return Results.NotFound(new { error = "PDF not found" });
        }

        return Results.Ok(result);
    }

    // Helpers
    private static bool CheckPdfAuthorization(Api.BoundedContexts.Authentication.Application.DTOs.UserDto user, PdfOwnershipResult pdf)
    {
        // #3994: a superadmin counts as an admin. An unknown role is not an admin.
        bool isAdmin = Role.TryParse(user.Role, out var role) && role.HasPermission(Role.Admin);
        bool isOwner = pdf.UploadedByUserId == user.Id;
        return isAdmin || isOwner;
    }

    private static Task LogPdfAccessDeniedAsync(AuditService auditService, string userId, string action, string pdfId, string role, Guid? ownerId, CancellationToken ct)
    {
        return auditService.LogAsync(
                userId,
                "ACCESS_DENIED",
                "PdfDocument",
                pdfId,
                "Denied",
                $"User attempted to {action} PDF owned by another user. User role: {role}, Owner: {(ownerId is { } owner ? owner.ToString() : "none")}. RLS scope: own resources only.",
                null,
                null,
                ct);
    }
}
