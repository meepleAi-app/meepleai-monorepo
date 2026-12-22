using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Administration.Application.Queries;
using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.Extensions;
using Api.Infrastructure.Security;
using Api.Models;
using Api.Routing;
using Api.SharedKernel.Application.DTOs;
using Api.Helpers;
using MediatR;

#pragma warning disable MA0048 // File name must match type name - Endpoints and DTOs in same file
namespace Api.Routing.Admin;

internal static class AdminUserSearchCrudEndpoints
{
    public static void MapSearchCrudEndpoints(RouteGroupBuilder group)
    {
        MapUserSearchEndpoints(group);
        MapUserCrudEndpoints(group);
    }

    private static void MapUserSearchEndpoints(RouteGroupBuilder group)
    {
        // User search endpoint (authenticated users)
        group.MapGet("/users/search", HandleSearchUsers)
        .RequireSession() // Issue #1446: Automatic session validation
        .RequireRateLimiting("UsersSearch") // Issue #950 (W1-PR2): bound enumeration
        .WithName("SearchUsers")
        .WithTags("Users")
        .WithDescription("Search active users by display name, among those the caller can reach (#5447): who already played with them (a night where both are seated, a live game both agreed to) or turned on findableByName; never the caller. A generated name (Player- and seven hex digits) is found only written whole, and a term with an @ finds nobody (#5374). The email in the result is masked, domain included (#4727, #5374). Issue #950 W1-PR2: player invite autocomplete; default limit=10, max=50, rate-limited 10 req/s per user")
        .Produces<IEnumerable<UserSearchResultDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status429TooManyRequests);
    }

    private static void MapUserCrudEndpoints(RouteGroupBuilder group)
    {
        group.MapGet("/admin/users", HandleGetUsers)
        .WithName("GetUsers")
        .WithTags("Admin");

        group.MapPost("/admin/users", HandleCreateUser)
        .WithName("CreateUser")
        .WithTags("Admin");

        group.MapPut("/admin/users/{id}", HandleUpdateUser)
        .WithName("UpdateUser")
        .WithTags("Admin");

        group.MapDelete("/admin/users/{id}", HandleDeleteUser)
        .WithName("DeleteUser")
        .WithTags("Admin");
    }

    private static async Task<IResult> HandleSearchUsers(
        string query,
        IMediator mediator,
        HttpContext context,
        ILogger<Program> logger,
        CancellationToken ct,
        int? limit = null)
    {
        // Session validated by RequireSessionFilter
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        // Issue #950 (W1-PR2): clamp limit to [1, 50]. Default 10 preserves legacy
        // @mention autocomplete behavior; the wizard's invite picker (spec §7b.1)
        // can request up to 50 for richer suggestions.
        var clamped = Math.Clamp(limit ?? 10, 1, 50);

        // #5333: the term is not logged: it may be somebody's name, or an address the search refuses (#5374).
        logger.LogInformation(
            "User {UserId} searching for users, limit: {Limit}",
            session!.Principal!.Subject.Id,
            clamped);

        // #5447: the search is relative to the caller: who played with them, or chose to be found by name.
        var searchQuery = new SearchUsersQuery(session.Principal!.Subject.Id, query, MaxResults: clamped);
        var users = await mediator.Send(searchQuery, ct).ConfigureAwait(false);

        return Results.Ok(users);
    }

    private static async Task<IResult> HandleGetUsers(
        HttpContext context,
        IMediator mediator,
        CancellationToken ct,
        string? search = null,
        string? role = null,
        string? status = null,
        string? tier = null,        // Issue #3698: Filter by tier
        string? sortBy = null,
        string? sortOrder = "desc",
        int page = 1,
        int limit = 20)
    {
        var (authorized, _, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        var query = new GetAllUsersQuery(search, role, status, tier, sortBy, sortOrder, page, limit);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Json(result);
    }

    private static async Task<IResult> HandleCreateUser(
        CreateUserRequest request,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        logger.LogInformation("Admin {AdminId} creating new user with email {Email}", session!.Principal!.Subject.Id, DataMasking.MaskEmail(request.Email));
        var command = new CreateUserCommand(request.Email, request.Password, request.DisplayName, request.Role ?? "user");
        var user = await mediator.Send(command, ct).ConfigureAwait(false);
        logger.LogInformation("User {UserId} created successfully", user.Id);
        return Results.Created($"/api/v1/admin/users/{user.Id}", user);
    }

    private static async Task<IResult> HandleUpdateUser(
        string id,
        UpdateUserRequest request,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        logger.LogInformation("Admin {AdminId} updating user {UserId}", session!.Principal!.Subject.Id, LogSanitizer.Sanitize(id));
        var command = new UpdateUserCommand(id, request.Email, request.DisplayName, request.Role, session.Principal!.EffectiveActor.Role);
        var user = await mediator.Send(command, ct).ConfigureAwait(false);
        logger.LogInformation("User {UserId} updated successfully", LogSanitizer.Sanitize(id));
        return Results.Ok(user);
    }

    private static async Task<IResult> HandleDeleteUser(
        string id,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var (authorized, session, error) = context.RequireAdminSession();
        if (!authorized) return error!;

        logger.LogInformation("Admin {AdminId} deleting user {UserId}", session!.Principal!.Subject.Id, LogSanitizer.Sanitize(id));
        var command = new DeleteUserCommand(id, session.Principal!.Subject.Id.ToString());
        await mediator.Send(command, ct).ConfigureAwait(false);
        logger.LogInformation("User {UserId} deleted successfully", LogSanitizer.Sanitize(id));
        return Results.NoContent();
    }
}
