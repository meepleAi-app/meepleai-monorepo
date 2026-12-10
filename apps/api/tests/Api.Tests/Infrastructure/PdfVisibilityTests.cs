using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Infrastructure;

/// <summary>#5281: who sees a PDF, who reads its file, who makes it public, and when it is born public — one rule.</summary>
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

    // #5289: taking a PDF out of the search hides it from every answer. A public catalog PDF answers everyone, and an
    // approved contribution is the catalog's: only the staff take them out, or put them back.
    [Theory]
    [InlineData("user", true, false, false)]   // a public catalog PDF
    [InlineData("creator", true, false, false)]
    [InlineData("editor", true, false, true)]
    [InlineData("admin", true, false, true)]
    [InlineData("user", true, true, false)]    // an approved contribution, public as it is born
    [InlineData("user", false, true, false)]   // an approved contribution the staff made private
    [InlineData("editor", false, true, true)]
    [InlineData("user", false, false, true)]   // the user's own upload, not public
    public void TakingAPdfOutOfTheSearch_IsTheStaffs_ForWhatAnswersEveryone(
        string role, bool isPublic, bool contributed, bool expected)
    {
        PdfVisibility.MayChangeWhetherItAnswers(role, isPublic, Game, null, contributed ? Guid.NewGuid() : null)
            .Should().Be(expected);
    }

    [Fact]
    public void OnAPrivateGame_TheOwnerMayTakeEvenAPublicPdfOutOfTheSearch()
    {
        PdfVisibility.MayChangeWhetherItAnswers("user", isPublic: true, null, PrivateGame, contributorId: null).Should().BeTrue();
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

    /// <summary>What a PDF is, for the rule of its file.</summary>
    public enum FileKind
    {
        PublicOnACatalogGame,
        NotPublicOnACatalogGame,
        OnAPrivateGame,
        PublicOnAPrivateGame,
        /// <summary>A library entry's "private" PDF (#5290): both ids set, the private one wins.</summary>
        OnAPrivateGameOfACatalogGame,
        OfNoGame,
        PublicOfNoGame,
    }

    /// <summary>Who asks for the file.</summary>
    public enum FileRequester
    {
        TheUploader,
        AnAdmin,
        ADeclaredOwnerOfTheGame,
        SomeoneElse,
    }

    [Theory]
    [InlineData(FileKind.PublicOnACatalogGame, FileRequester.TheUploader, true)]
    [InlineData(FileKind.PublicOnACatalogGame, FileRequester.AnAdmin, true)]
    [InlineData(FileKind.PublicOnACatalogGame, FileRequester.ADeclaredOwnerOfTheGame, true)]
    [InlineData(FileKind.PublicOnACatalogGame, FileRequester.SomeoneElse, true)]
    [InlineData(FileKind.NotPublicOnACatalogGame, FileRequester.TheUploader, true)]
    [InlineData(FileKind.NotPublicOnACatalogGame, FileRequester.AnAdmin, true)]
    [InlineData(FileKind.NotPublicOnACatalogGame, FileRequester.ADeclaredOwnerOfTheGame, true)]
    [InlineData(FileKind.NotPublicOnACatalogGame, FileRequester.SomeoneElse, false)]
    [InlineData(FileKind.OnAPrivateGame, FileRequester.TheUploader, true)]
    [InlineData(FileKind.OnAPrivateGame, FileRequester.AnAdmin, true)]
    [InlineData(FileKind.OnAPrivateGame, FileRequester.ADeclaredOwnerOfTheGame, false)]
    [InlineData(FileKind.OnAPrivateGame, FileRequester.SomeoneElse, false)]
    [InlineData(FileKind.PublicOnAPrivateGame, FileRequester.TheUploader, true)]
    [InlineData(FileKind.PublicOnAPrivateGame, FileRequester.AnAdmin, true)]
    [InlineData(FileKind.PublicOnAPrivateGame, FileRequester.ADeclaredOwnerOfTheGame, true)]
    [InlineData(FileKind.PublicOnAPrivateGame, FileRequester.SomeoneElse, true)]
    [InlineData(FileKind.OnAPrivateGameOfACatalogGame, FileRequester.TheUploader, true)]
    [InlineData(FileKind.OnAPrivateGameOfACatalogGame, FileRequester.AnAdmin, true)]
    [InlineData(FileKind.OnAPrivateGameOfACatalogGame, FileRequester.ADeclaredOwnerOfTheGame, false)]
    [InlineData(FileKind.OnAPrivateGameOfACatalogGame, FileRequester.SomeoneElse, false)]
    [InlineData(FileKind.OfNoGame, FileRequester.TheUploader, true)]
    [InlineData(FileKind.OfNoGame, FileRequester.AnAdmin, true)]
    [InlineData(FileKind.OfNoGame, FileRequester.ADeclaredOwnerOfTheGame, false)]
    [InlineData(FileKind.OfNoGame, FileRequester.SomeoneElse, false)]
    [InlineData(FileKind.PublicOfNoGame, FileRequester.TheUploader, true)]
    [InlineData(FileKind.PublicOfNoGame, FileRequester.AnAdmin, true)]
    [InlineData(FileKind.PublicOfNoGame, FileRequester.ADeclaredOwnerOfTheGame, true)]
    [InlineData(FileKind.PublicOfNoGame, FileRequester.SomeoneElse, true)]
    public void TheFile_IsReadByWhomTheRuleSays(FileKind kind, FileRequester requester, bool expected)
    {
        // #5281, decision of 2026-12-09 (ADR-101 §10): a public PDF is anyone's, whatever its game; one that is not
        // public is its uploader's, an admin's, and — on a catalog game — of whoever declared to own that game. A public
        // PDF of a private game used to stay its uploader's, while the KB views showed its chunks to everyone.
        var uploader = Guid.NewGuid();
        var file = FileOf(kind, uploader);

        var mayRead = PdfVisibility.MayReadTheFile(
            file,
            requester == FileRequester.TheUploader ? uploader : Guid.NewGuid(),
            requesterIsAdmin: requester == FileRequester.AnAdmin,
            requesterDeclaredOwnership: requester == FileRequester.ADeclaredOwnerOfTheGame);

        mayRead.Should().Be(expected);
    }

    [Fact]
    public void DeclaringOwnership_OpensTheFile_NotTheAnswers()
    {
        // The two permissions differ on purpose: the answers and the KB views read the public PDFs and one's own only.
        var file = FileOf(FileKind.NotPublicOnACatalogGame, uploader: Guid.NewGuid());
        var owner = Guid.NewGuid();

        PdfVisibility.MayReadTheFile(file, owner, requesterIsAdmin: false, requesterDeclaredOwnership: true).Should().BeTrue();
        PdfVisibility.IsVisibleTo(file.IsPublic, file.UploadedByUserId, PdfViewer.User(owner)).Should().BeFalse();
    }

    [Fact]
    public void NobodyAsking_DoesNotReadTheFileOfAPdfWhoseUploaderIsTheEmptyId()
    {
        var file = new PdfFileFacts(IsPublic: false, UploadedByUserId: Guid.Empty, SharedGameId: Game, PrivateGameId: null);

        PdfVisibility.MayReadTheFile(file, Guid.Empty, requesterIsAdmin: false, requesterDeclaredOwnership: false)
            .Should().BeFalse();
    }

    private static PdfFileFacts FileOf(FileKind kind, Guid uploader) => kind switch
    {
        FileKind.PublicOnACatalogGame => new(true, uploader, Game, null),
        FileKind.NotPublicOnACatalogGame => new(false, uploader, Game, null),
        FileKind.OnAPrivateGame => new(false, uploader, null, PrivateGame),
        FileKind.PublicOnAPrivateGame => new(true, uploader, null, PrivateGame),
        FileKind.OnAPrivateGameOfACatalogGame => new(false, uploader, Game, PrivateGame),
        FileKind.PublicOfNoGame => new(true, uploader, null, null),
        _ => new(false, uploader, null, null),
    };

    [Theory]
    [InlineData(FileKind.PublicOnACatalogGame, true)]
    [InlineData(FileKind.NotPublicOnACatalogGame, false)]
    [InlineData(FileKind.OnAPrivateGame, false)]
    [InlineData(FileKind.PublicOnAPrivateGame, false)]
    [InlineData(FileKind.OnAPrivateGameOfACatalogGame, false)]
    [InlineData(FileKind.OfNoGame, false)]
    [InlineData(FileKind.PublicOfNoGame, false)]
    public void TheCatalogCover_ComesOnlyFromAPublicPdfOfACatalogGame(FileKind kind, bool expected)
    {
        // #5281: the catalog cover is shown to everyone. A user's own upload on a catalog game became it.
        var file = FileOf(kind, uploader: Guid.NewGuid());

        PdfVisibility.MayBecomeTheCatalogCover(file.IsPublic, file.SharedGameId, file.PrivateGameId).Should().Be(expected);
    }

    [Fact]
    public void APublicPdfOfACatalogGameShownAsTheCover_IsAFileEveryoneMayRead()
    {
        // The cover rule is narrower than the file rule: whatever becomes the catalog cover, everyone may read anyway.
        foreach (var kind in Enum.GetValues<FileKind>())
        {
            var file = FileOf(kind, uploader: Guid.NewGuid());
            if (PdfVisibility.MayBecomeTheCatalogCover(file.IsPublic, file.SharedGameId, file.PrivateGameId))
            {
                PdfVisibility.MayReadTheFile(file, Guid.NewGuid(), requesterIsAdmin: false, requesterDeclaredOwnership: false)
                    .Should().BeTrue(kind.ToString());
            }
        }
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
