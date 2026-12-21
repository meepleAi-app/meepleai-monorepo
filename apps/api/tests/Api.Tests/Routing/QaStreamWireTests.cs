using System.Text.Json;
using Api.Models;
using Api.Routing;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;
using static Api.Tests.Integration.KnowledgeBase.QaStreamTestKit;

namespace Api.Tests.Routing;

/// <summary>
/// #5367 (D5): sul filo di <c>/agents/qa/stream</c> una citazione dice DOVE nel manuale, mai COSA c'è scritto. Il testo
/// del frammento resta al server, per il prompt, per il matcher in linea, per i follow-up e per il registro admin: lo
/// toglie <see cref="QaStreamWire.ForClient"/>, l'unico punto in cui la rotta serializza l'evento.
/// </summary>
/// <remarks>
/// Le opzioni sono quelle della rotta: camelCase, e nient'altro. Il filo vero, con il database e il manuale, lo prova la
/// caratterizzazione <c>StreamQaSseContractCharacterizationTests</c>.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5367")]
public sealed class QaStreamWireTests
{
    private const string RulebookText = "At setup each player draws five cards and keeps them hidden.";

    private static readonly JsonSerializerOptions Sse = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static RagStreamingEvent CitationsEvent(params Snippet[] snippets) =>
        new(StreamingEventType.Citations, new StreamingCitations(snippets), DateTime.UtcNow);

    private static JsonElement OnTheWire(RagStreamingEvent evt) =>
        JsonSerializer.SerializeToElement(QaStreamWire.ForClient(evt), Sse);

    private static List<JsonElement> CitationsOnTheWire(RagStreamingEvent evt) =>
        OnTheWire(evt).GetProperty("data").GetProperty("citations").EnumerateArray().ToList();

    [Fact]
    public void ForClient_Citations_SayWhereButNotWhat()
    {
        var evt = CitationsEvent(
            new Snippet(RulebookText, "PDF:a", 3, 0, 0.9f),
            // Un documento che non sa dire la pagina dei suoi passaggi (#4819): la chiave resta, a null.
            new Snippet(RulebookText, "PDF:b", null, 0, 0.5f));

        var wire = OnTheWire(evt);
        var citations = wire.GetProperty("data").GetProperty("citations").EnumerateArray().ToList();

        citations.Should().HaveCount(2);
        citations.Should().AllSatisfy(c => KeysOf(c).Should().BeEquivalentTo("source", "page", "line", "score"));
        citations[0].GetProperty("source").GetString().Should().Be("PDF:a");
        citations[0].GetProperty("page").GetInt32().Should().Be(3);
        citations[0].GetProperty("score").GetSingle().Should().BeApproximately(0.9f, 0.0001f);
        citations[1].GetProperty("page").ValueKind.Should().Be(JsonValueKind.Null);
        wire.GetRawText().Should().NotContain("five cards");
    }

    [Fact]
    public void ForClient_Citations_KeepTheRegionsOfTheFullTier()
    {
        var snippet = new Snippet(RulebookText, "PDF:a", 3, 0, 0.9f)
        {
            regions = [new CitationRegion(3, 0.1, 0.2, 0.5, 0.05)],
            charStart = 100,
            charEnd = 160,
        };

        var citation = CitationsOnTheWire(CitationsEvent(snippet)).Single();

        KeysOf(citation).Should().BeEquivalentTo("source", "page", "line", "score", "regions", "charStart", "charEnd");
        citation.GetProperty("charStart").GetInt32().Should().Be(100);
        citation.GetProperty("charEnd").GetInt32().Should().Be(160);
        var region = citation.GetProperty("regions").EnumerateArray().Should().ContainSingle().Which;
        KeysOf(region).Should().BeEquivalentTo("page", "x", "y", "width", "height");
        region.GetProperty("page").GetInt32().Should().Be(3);
        citation.GetRawText().Should().NotContain("five cards");
    }

    [Fact]
    public void ForClient_Citations_LeaveTheServersEventWithItsText()
    {
        var evt = CitationsEvent(new Snippet(RulebookText, "PDF:a", 3, 0, 0.9f));

        var forClient = QaStreamWire.ForClient(evt);

        forClient.Should().NotBeSameAs(evt);
        evt.Data.Should().BeOfType<StreamingCitations>()
            .Which.citations.Should().ContainSingle().Which.text.Should().Be(RulebookText);
    }

    [Fact]
    public void ForClient_AnyOtherEvent_IsTheSameObject()
    {
        RagStreamingEvent[] others =
        [
            new(StreamingEventType.Token, new StreamingToken("Five"), DateTime.UtcNow),
            new(StreamingEventType.Complete, new StreamingComplete(0, 10, 5, 15, 0.8), DateTime.UtcNow),
            new(StreamingEventType.Error, new StreamingError("No.", "NO_RESULTS"), DateTime.UtcNow),
        ];

        foreach (var evt in others)
        {
            QaStreamWire.ForClient(evt).Should().BeSameAs(evt, $"un evento {evt.Type} non porta citazioni");
        }
    }
}
