using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// #5288: the status of a rulebook in the chat's game picker (<c>GET /users/{userId}/games/with-kb</c>). "ready" is a
/// searchable index (<c>KbIndex</c>), whatever the PDF's processing state: a queued reindex puts an indexed PDF back to
/// <c>Pending</c> and a failed reindex leaves it <c>Failed</c>, both with the old index still answering. A <c>Ready</c>
/// PDF without a searchable index is "processing" only while its index is being written; otherwise (no index, an empty
/// one, a failed one, a legacy pending one) nothing is under way and the answers have nothing to read: "failed", as the
/// chat's documents say of an empty index. The other statuses describe the processing.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5288")]
public sealed class GetGamesWithKbKbStatusTests
{
    [Theory]
    // A searchable index answers, whatever the state the PDF is in.
    [InlineData(true, "Pending", "completed", "ready")]
    [InlineData(true, "Failed", "completed", "ready")]
    [InlineData(true, "Ready", "completed", "ready")]
    [InlineData(true, "Indexing", "completed", "ready")]
    // Without one, a Ready PDF waits only for an index being written (review of #5288).
    [InlineData(false, "Ready", "processing", "processing")]
    [InlineData(false, "Ready", "PROCESSING", "processing")]
    // A "pending" index is legacy: an old ReEmbed import left it, and nothing picks it up (#4725).
    [InlineData(false, "Ready", "pending", "failed")]
    // The demo seed, a share-request copy made before #5279: nothing indexes it.
    [InlineData(false, "Ready", null, "failed")]
    [InlineData(false, "Ready", "completed", "failed")] // an empty index
    [InlineData(false, "Ready", "failed", "failed")]
    // The other states describe the processing, whatever the index.
    [InlineData(false, "Pending", null, "pending")]
    [InlineData(false, "Uploading", null, "pending")]
    [InlineData(false, "Extracting", null, "processing")]
    [InlineData(false, "Chunking", null, "processing")]
    [InlineData(false, "Embedding", null, "processing")]
    [InlineData(false, "Indexing", "processing", "processing")]
    [InlineData(false, "Failed", null, "failed")]
    [InlineData(false, "Bogus", null, "unknown")]
    [InlineData(false, null, null, "unknown")]
    public void KbStatusOf_IsReady_OnlyWithASearchableIndex(
        bool isIndexed, string? processingState, string? indexStatus, string expected)
    {
        GetGamesWithKbQueryHandler.KbStatusOf(isIndexed, processingState, indexStatus).Should().Be(expected);
    }
}
