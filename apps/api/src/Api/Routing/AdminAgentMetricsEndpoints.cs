using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.Filters;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// Admin endpoints for Agent Metrics Dashboard.
/// Issue #3382: Agent Metrics Dashboard - Usage, Costs, Accuracy.
/// </summary>
internal static class AdminAgentMetricsEndpoints
{
    public static void MapAdminAgentMetricsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/admin/agents/metrics")
            .WithTags("Admin - Agent Metrics")
            .AddEndpointFilter<RequireAdminSessionFilter>();

        // GET /api/v1/admin/agents/metrics
        // Get aggregated agent metrics with optional filters
        group.MapGet("/", GetAgentMetrics)
            .WithName("GetAgentMetrics")
            .WithSummary("Get aggregated agent metrics")
            .WithDescription(@"
Returns aggregated metrics for all agents including:
- Total invocations, tokens, and cost
- Average latency and confidence scores
- Top queries by frequency
- Cost breakdown by model
- Usage over time series

**Filters:**
- startDate/endDate: Date range (default: last 30 days)
- typologyId: Filter by specific typology
- strategy: Filter by strategy name
");
    }

    private static async Task<IResult> GetAgentMetrics(
        [FromServices] IMediator mediator,
        [FromQuery] DateOnly? startDate,
        [FromQuery] DateOnly? endDate,
        [FromQuery] Guid? typologyId,
        [FromQuery] string? strategy,
        CancellationToken ct)
    {
        var query = new GetAgentMetricsQuery(
            StartDate: startDate,
            EndDate: endDate,
            TypologyId: typologyId,
            Strategy: strategy);

        var metrics = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(metrics);
    }
}
