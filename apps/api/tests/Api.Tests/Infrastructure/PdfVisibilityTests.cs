using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Infrastructure;

/// <summary>#5281: who sees a PDF, who makes it public, and when it is born public — one rule.</summary>
[Trait("Category", TestCategories.Unit)]
[Trait("Issue", "5281")]
public sealed class PdfVisibilityTests
{
    private static readonly Guid Game = Guid.NewGuid();
    private static readonly Guid PrivateGame = Guid.NewGuid();

    [Theory]
    [InlineData("user", false)]
    [InlineData("creator", false)]
    [InlineData("editor", true)]
    [InlineData("admin", true)]
    [InlineData("superadmin", true)]
    [InlineData("Admin", true)] // roles are matched case-insensitively, as Role does
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("root", false)] // an unknown role fails closed
    public void OnACatalogGame_OnlyTheStaffsUploadIsBornPublic(string? role, bool expected)
    {
        PdfVisibility.IsPublicAtCreation(role, Game, null).Should().Be(expected);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("user")]
    public void APrivateGamesPdf_IsBornPrivate_WhoeverUploadsIt(string role)
    {
        PdfVisibility.IsPublicAtCreation(role, null, PrivateGame).Should().BeFalse();
        // A record naming both keeps the private one (the chunked upload drops the catalog id): still private.
        PdfVisibility.IsPublicAtCreation(role, Game, PrivateGame).Should().BeFalse();
    }

    [Fact]
    public void APdfOfNoGame_IsBornPrivate()
    {
        PdfVisibility.IsPublicAtCreation("admin", null, null).Should().BeFalse();
    }

    [Theory]
    [InlineData("user", false)]
    [InlineData("creator", false)]
    [InlineData("editor", true)]
    [InlineData("admin", true)]
    [InlineData("superadmin", true)]
    [InlineData(null, false)]
    public void OnACatalogGame_OnlyTheStaffMayMakeAPdfPublic(string? role, bool expected)
    {
        PdfVisibility.MayMakePublic(role, Game, null).Should().Be(expected);
    }

    [Fact]
    public void OnAPrivateGame_TheOwnerMayMakeTheirPdfPublic()
    {
        // Whether the caller may touch the PDF at all (its owner, or an admin) is checked by the caller.
        PdfVisibility.MayMakePublic("user", null, PrivateGame).Should().BeTrue();
    }

    [Theory]
    [InlineData("user", false)]
    [InlineData("creator", false)]
    [InlineData("editor", true)]
    [InlineData("admin", true)]
    public void AnApprovedContribution_OnlyTheStaffMayMakeItPrivate(string role, bool expected)
    {
        PdfVisibility.MayMakePrivate(role, contributorId: Guid.NewGuid()).Should().Be(expected);
    }

    [Fact]
    public void AnyOtherPdf_ItsOwnerMayMakeItPrivate()
    {
        PdfVisibility.MayMakePrivate("user", contributorId: null).Should().BeTrue();
    }

    [Fact]
    public void AUserSees_ThePublicPdfsAndTheirOwn_NotSomebodyElsesPrivateOne()
    {
        var me = Guid.NewGuid();
        var someoneElse = Guid.NewGuid();
        var visible = PdfVisibility.VisibleToUser(me).Compile();

        visible(Pdf(isPublic: true, uploadedBy: someoneElse)).Should().BeTrue();
        visible(Pdf(isPublic: false, uploadedBy: me)).Should().BeTrue();
        visible(Pdf(isPublic: false, uploadedBy: someoneElse)).Should().BeFalse();
    }

    /// <summary>Who asks, relative to the PDF's uploader.</summary>
    public enum Asker
    {
        TheUploader,
        SomeoneElse,
        Nobody,
    }

    [Theory]
    [InlineData(true, Asker.TheUploader, true)]
    [InlineData(true, Asker.SomeoneElse, true)]
    [InlineData(true, Asker.Nobody, true)]
    [InlineData(false, Asker.TheUploader, true)]
    [InlineData(false, Asker.SomeoneElse, false)]
    [InlineData(false, Asker.Nobody, false)]
    public void TheInMemoryTwin_AgreesWithTheCompiledExpression_OnEveryCombination(bool isPublic, Asker asker, bool expected)
    {
        // #5281: the KB views and the readiness of a game's documents decide in memory; the searches with the
        // expression. Two writings of one rule: they must give the same answer on every combination.
        var uploader = Guid.NewGuid();
        var viewer = asker switch
        {
            Asker.TheUploader => PdfViewer.User(uploader),
            Asker.SomeoneElse => PdfViewer.User(Guid.NewGuid()),
            _ => PdfViewer.PublicOnly,
        };

        var inMemory = PdfVisibility.IsVisibleTo(isPublic, uploader, viewer);
        var compiled = PdfVisibility.VisibleTo(viewer).Compile()(Pdf(isPublic, uploader));

        inMemory.Should().Be(expected);
        compiled.Should().Be(expected, "the expression and its in-memory twin are the same rule");
    }

    [Fact]
    public void NobodyAsking_DoesNotSeeAPdfWhoseUploaderIsTheEmptyId()
    {
        // PublicOnly carries no user: an empty uploader id must not match "nobody".
        PdfVisibility.IsVisibleTo(isPublic: false, Guid.Empty, PdfViewer.PublicOnly).Should().BeFalse();
    }

    [Fact]
    public void TheInMemoryTwin_RefusesAMissingViewer()
    {
        var act = () => PdfVisibility.IsVisibleTo(isPublic: true, Guid.NewGuid(), null!);

        act.Should().Throw<ArgumentNullException>();
    }

    private static PdfDocumentEntity Pdf(bool isPublic, Guid uploadedBy) => new()
    {
        FileName = "rules.pdf",
        FilePath = "pdfs/x/y_rules.pdf",
        UploadedByUserId = uploadedBy,
        IsPublic = isPublic,
        SharedGameId = Game,
    };
}
