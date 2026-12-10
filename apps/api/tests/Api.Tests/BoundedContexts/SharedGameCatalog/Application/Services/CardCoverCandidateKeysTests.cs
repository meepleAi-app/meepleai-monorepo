using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Services;

/// <summary>
/// #5305: le chiavi da cui si legge la copertina per la tinta, nell'ordine in cui
/// <c>CoverUrlResolver.ResolveForContextWithSourceAsync(…, CoverContext.Card, …)</c> prova le sue fonti:
/// l'assegnazione dell'admin per la card (prima il ritaglio, poi la sorgente scelta), poi PDF, BGG
/// ri-ospitata, Wikidata. Le colonne <c>ImageUrl</c>/<c>ThumbnailUrl</c> non ci sono: possono essere URL
/// di BGG (ADR-059 §5), e la tinta si calcola solo dal nostro storage.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
public sealed class CardCoverCandidateKeysTests
{
    [Fact]
    public void Without_covers_there_is_nothing_to_read()
    {
        CoverUrlResolver.CardCoverCandidateKeys(new CardCoverKeys(null, null, null, null, null, null))
            .Should().BeEmpty();
    }

    [Fact]
    public void Implicit_precedence_is_pdf_then_bgg_then_wikidata_with_physical_keys()
    {
        var keys = new CardCoverKeys(
            PdfCoverR2Key: "pdf-covers/p1",
            BggCoverR2Key: "bgg-covers/42/cover.jpg",
            WikidataCoverR2Key: "wikidata-covers/w1",
            ManualCoverR2Key: "manual-covers/m1",
            CardAssignmentSource: null,
            CardCropR2Key: null);

        CoverUrlResolver.CardCoverCandidateKeys(keys).Should().Equal(
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/p1"),
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Bgg, "bgg-covers/42/cover.jpg"),
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Wikidata, "wikidata-covers/w1"));
    }

    [Fact]
    public void A_card_assignment_comes_first_crop_then_pinned_source()
    {
        var keys = new CardCoverKeys(
            PdfCoverR2Key: "pdf-covers/p1",
            BggCoverR2Key: null,
            WikidataCoverR2Key: "wikidata-covers/w1",
            ManualCoverR2Key: "manual-covers/m1",
            CardAssignmentSource: CoverAssignmentSource.Manual,
            CardCropR2Key: "covers/crops/g1/card.webp");

        CoverUrlResolver.CardCoverCandidateKeys(keys).Should().Equal(
            "covers/crops/g1/card.webp",
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Manual, "manual-covers/m1"),
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/p1"),
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Wikidata, "wikidata-covers/w1"));
    }

    [Fact]
    public void A_pinned_source_already_in_the_implicit_list_is_not_repeated()
    {
        var keys = new CardCoverKeys(
            PdfCoverR2Key: "pdf-covers/p1",
            BggCoverR2Key: null,
            WikidataCoverR2Key: "wikidata-covers/w1",
            ManualCoverR2Key: null,
            CardAssignmentSource: CoverAssignmentSource.Wikidata,
            CardCropR2Key: null);

        CoverUrlResolver.CardCoverCandidateKeys(keys).Should().Equal(
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Wikidata, "wikidata-covers/w1"),
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/p1"));
    }

    [Fact]
    public void A_pinned_source_without_its_key_is_skipped()
    {
        var keys = new CardCoverKeys(
            PdfCoverR2Key: "pdf-covers/p1",
            BggCoverR2Key: null,
            WikidataCoverR2Key: null,
            ManualCoverR2Key: null,
            CardAssignmentSource: CoverAssignmentSource.Manual,
            CardCropR2Key: null);

        CoverUrlResolver.CardCoverCandidateKeys(keys).Should().Equal(
            CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/p1"));
    }
}
