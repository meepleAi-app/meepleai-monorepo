using System.Text.Json;
using Api.BoundedContexts.KbQuality.Domain.Evaluation;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Domain;

/// <summary>
/// #5515, gruppo D: le tracce admin (richieste di cancellazione, documenti dei giochi condivisi, template di stato,
/// analisi dei regolamenti, scenari del playground, valutazioni dei documenti) restano quando chi le ha lasciate cancella
/// l'account. La chiave SET NULL mette l'autore a NULL: la ricostruzione dalla riga lo accetta e la riga si usa ancora,
/// mentre una riga nuova vuole ancora il suo autore.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class DeletedAuthorAdminTracesTests
{
    private static readonly DateTime CreatedAt = new(2026, 11, 2, 18, 30, 0, DateTimeKind.Utc);

    // ---- richieste di cancellazione ----

    [Fact]
    public void DeleteRequest_WhoseEditorIsGone_IsRestored_AndAnAdminStillApprovesIt()
    {
        var request = PendingDeleteRequestWithoutRequester();
        var admin = Guid.NewGuid();

        request.RequestedBy.Should().BeNull("the editor who asked deleted the account");
        request.Approve(admin, "Doppione");

        request.Status.Should().Be(DeleteRequestStatus.Approved);
        request.ReviewedBy.Should().Be(admin);
    }

    [Fact]
    public void DeleteRequest_WhoseEditorIsGone_IsRestored_AndAnAdminStillRejectsIt()
    {
        var request = PendingDeleteRequestWithoutRequester();
        var admin = Guid.NewGuid();

        request.Reject(admin, "Il gioco resta");

        request.Status.Should().Be(DeleteRequestStatus.Rejected);
        request.ReviewedBy.Should().Be(admin);
        request.RequestedBy.Should().BeNull();
    }

    [Fact]
    public void DeleteRequest_ANewOne_StillNeedsItsEditor()
    {
        var act = () => SharedGameDeleteRequest.Create(Guid.NewGuid(), Guid.Empty, "Doppione");

        act.Should().Throw<ArgumentException>().WithParameterName("requestedBy");
    }

    // ---- documenti dei giochi condivisi ----

    [Fact]
    public void SharedGameDocument_WhoseAuthorIsGone_IsRestored_AndAnAdminStillApprovesIt()
    {
        var document = new SharedGameDocument(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), SharedGameDocumentType.Rulebook, "1.0", isActive: true,
            tags: null, CreatedAt, createdBy: null);
        var admin = Guid.NewGuid();

        document.CreatedBy.Should().BeNull("the admin who linked the document deleted the account");
        document.Approve(admin);

        document.ApprovalStatus.Should().Be(DocumentApprovalStatus.Approved);
        document.ApprovedBy.Should().Be(admin);
    }

    [Fact]
    public void SharedGameDocument_ANewOne_StillNeedsItsAuthor()
    {
        var act = () => SharedGameDocument.Create(
            Guid.NewGuid(), Guid.NewGuid(), SharedGameDocumentType.Rulebook, "1.0", Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("createdBy");
    }

    // ---- template di stato ----

    [Fact]
    public void GameStateTemplate_WhoseAuthorIsGone_IsRestored_AndStillRenamed()
    {
        using var schema = JsonDocument.Parse("""{"type":"object"}""");
        var template = new GameStateTemplate(
            Guid.NewGuid(), Guid.NewGuid(), "Plancia", schema, "1.0", isActive: true, GenerationSource.Manual,
            confidenceScore: null, CreatedAt, createdBy: null);

        template.CreatedBy.Should().BeNull("the editor who created the template deleted the account");
        template.UpdateName("Plancia del giocatore");

        template.Name.Should().Be("Plancia del giocatore");
    }

    [Fact]
    public void GameStateTemplate_ANewOne_StillNeedsItsAuthor()
    {
        using var schema = JsonDocument.Parse("""{"type":"object"}""");

        var act = () => GameStateTemplate.CreateManual(Guid.NewGuid(), "Plancia", schema, Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("createdBy");
    }

    // ---- analisi dei regolamenti ----

    [Fact]
    public void RulebookAnalysis_WhoseAuthorIsGone_IsRestored_AndStillDeactivated()
    {
        var analysis = new RulebookAnalysis(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Catan", "Riassunto", ["Commercio"],
            victoryConditions: null, resources: [], gamePhases: [], commonQuestions: [], confidenceScore: 0.9m,
            version: "1.0", isActive: true, GenerationSource.AI, CreatedAt, createdBy: null);

        analysis.CreatedBy.Should().BeNull("the admin who started the analysis deleted the account");
        analysis.Deactivate();

        analysis.IsActive.Should().BeFalse();
    }

    // ---- scenari del playground e valutazioni dei documenti ----

    [Fact]
    public void PlaygroundTestScenario_ANewOne_StillNeedsItsAuthor()
    {
        var act = () => PlaygroundTestScenario.Create(
            "Saluto", "Un saluto", ScenarioCategory.Greeting,
            [new ScenarioMessage { Role = "user", Content = "Ciao" }], Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("createdBy");
    }

    [Fact]
    public void DocumentEvaluationRun_ANewOne_StillNeedsTheAdminWhoStartsIt()
    {
        var act = () => DocumentEvaluationRun.Create(Guid.NewGuid(), "v1", Guid.Empty, reuseSeed: null);

        act.Should().Throw<ArgumentException>().WithParameterName("triggeredByAdminId");
    }

    private static SharedGameDeleteRequest PendingDeleteRequestWithoutRequester() =>
        new(Guid.NewGuid(), Guid.NewGuid(), requestedBy: null, "Doppione", DeleteRequestStatus.Pending,
            reviewedBy: null, reviewComment: null, CreatedAt, reviewedAt: null);
}
