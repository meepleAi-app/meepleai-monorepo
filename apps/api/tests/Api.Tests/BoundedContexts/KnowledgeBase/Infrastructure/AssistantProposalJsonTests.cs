using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure;

/// <summary>
/// La forma jsonb delle tre colonne di <c>assistant_proposals</c>. È un contratto persistito: rinominare una
/// proprietà del dominio non deve cambiare ciò che è scritto nel database.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4275")]
public sealed class AssistantProposalJsonTests
{
    private static readonly Guid Marco = Guid.Parse("00000000-0000-0000-0000-000000000001");

    [Fact]
    public void Payload_IsCamelCase_AndSurvivesARoundTrip()
    {
        var payload = new AssistantProposalPayload(Marco, "Marco", "punti", 2, -3);

        var json = AssistantProposalJson.Serialize(payload);

        json.Should().Be("""{"playerId":"00000000-0000-0000-0000-000000000001","playerName":"Marco","dimension":"punti","round":2,"points":-3}""");
        AssistantProposalJson.DeserializePayload(json).Should().Be(payload);
    }

    [Fact]
    public void Expectation_AndConfirmation_SurviveARoundTrip()
    {
        var expected = new AssistantProposalExpectation(CellValue: 7, TurnIndex: null, CellWasEmpty: false);
        var confirmed = new AssistantProposalConfirmation(3);

        AssistantProposalJson.DeserializeExpectation(AssistantProposalJson.Serialize(expected)).Should().Be(expected);
        AssistantProposalJson.DeserializeConfirmation(AssistantProposalJson.Serialize(confirmed)).Should().Be(confirmed);
        AssistantProposalJson.Serialize(expected).Should().Be("""{"cellValue":7,"turnIndex":null,"cellWasEmpty":false}""");
    }

    /// <summary>
    /// #4728: le proposte scritte prima non hanno <c>cellWasEmpty</c>. Si leggono come «non si sa», non come
    /// «non era vuota»: il client non deve svuotare né riempire una cella sulla base di un dato che non c'è.
    /// </summary>
    [Fact]
    public void AnExpectation_WrittenBeforeCellWasEmpty_ReadsAsUnknown()
    {
        AssistantProposalJson.DeserializeExpectation("""{"cellValue":7,"turnIndex":null}""")
            .Should().Be(new AssistantProposalExpectation(CellValue: 7, TurnIndex: null, CellWasEmpty: null));
    }

    [Fact]
    public void AnEmptyCell_SurvivesARoundTrip()
    {
        var expected = new AssistantProposalExpectation(CellValue: 0, TurnIndex: null, CellWasEmpty: true);

        AssistantProposalJson.Serialize(expected).Should().Be("""{"cellValue":0,"turnIndex":null,"cellWasEmpty":true}""");
        AssistantProposalJson.DeserializeExpectation(AssistantProposalJson.Serialize(expected)).Should().Be(expected);
    }
}
