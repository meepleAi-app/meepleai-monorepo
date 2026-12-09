using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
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

    private static PdfDocumentEntity Pdf(bool isPublic, Guid uploadedBy) => new()
    {
        FileName = "rules.pdf",
        FilePath = "pdfs/x/y_rules.pdf",
        UploadedByUserId = uploadedBy,
        IsPublic = isPublic,
        SharedGameId = Game,
    };
}
