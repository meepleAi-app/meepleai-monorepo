using Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;

[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5452")]
public sealed class ApplyBggPackageCoverCommandValidatorTests
{
    private readonly ApplyBggPackageCoverCommandValidator _validator = new();

    [Fact]
    public void AValidCommand_Passes()
    {
        _validator.Validate(new ApplyBggPackageCoverCommand(Guid.NewGuid(), "bgg-covers/13/cover.png", Guid.NewGuid()))
            .IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("covers/13/cover.png")]
    [InlineData("user-covers/x/y/cover")]
    public void AKeyOutsideTheBggPrefix_IsRejected(string key)
    {
        _validator.Validate(new ApplyBggPackageCoverCommand(Guid.NewGuid(), key, Guid.NewGuid()))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void EmptyIds_AreRejected()
    {
        var result = _validator.Validate(new ApplyBggPackageCoverCommand(Guid.Empty, "bgg-covers/13/cover.png", Guid.Empty));

        result.Errors.Select(e => e.PropertyName).Should().BeEquivalentTo(["GameId", "AdminId"]);
    }
}
