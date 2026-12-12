using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// #5288: the status of a rulebook in the chat's game picker (<c>GET /users/{userId}/games/with-kb</c>). "ready" is a
/// searchable index (<c>KbIndex</c>), whatever the PDF's processing state: a queued reindex puts an indexed PDF back to
/// <c>Pending</c> and a failed reindex leaves it <c>Failed</c>, both with the old index still answering; a <c>Ready</c>
/// PDF without a searchable index is still waiting for it. The other statuses describe the processing.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5288")]
public sealed class GetGamesWithKbKbStatusTests
{
    [Theory]
    // A searchable index answers, whatever the state the PDF is in.
    [InlineData(true, "Pending", "ready")]
    [InlineData(true, "Failed", "ready")]
    [InlineData(true, "Ready", "ready")]
    [InlineData(true, "Indexing", "ready")]
    // Without one, Ready is a PDF still waiting for its index, like GetKbReadiness's VectorPending.
    [InlineData(false, "Ready", "processing")]
    [InlineData(false, "Pending", "pending")]
    [InlineData(false, "Uploading", "pending")]
    [InlineData(false, "Extracting", "processing")]
    [InlineData(false, "Chunking", "processing")]
    [InlineData(false, "Embedding", "processing")]
    [InlineData(false, "Indexing", "processing")]
    [InlineData(false, "Failed", "failed")]
    [InlineData(false, "Bogus", "unknown")]
    [InlineData(false, null, "unknown")]
    public void KbStatusOf_IsReady_OnlyWithASearchableIndex(bool isIndexed, string? processingState, string expected)
    {
        GetGamesWithKbQueryHandler.KbStatusOf(isIndexed, processingState).Should().Be(expected);
    }
}
