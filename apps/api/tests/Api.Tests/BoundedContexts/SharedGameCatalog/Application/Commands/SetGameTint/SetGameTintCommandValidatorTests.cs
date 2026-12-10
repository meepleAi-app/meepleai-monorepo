using Api.BoundedContexts.SharedGameCatalog.Application.Commands.SetGameTint;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Commands.SetGameTint;

[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
public sealed class SetGameTintCommandValidatorTests
{
    private readonly SetGameTintCommandValidator _validator = new();

    [Theory]
    [InlineData(GameTint.Bosco)]
    [InlineData(GameTint.Sabbia)]
    [InlineData(null)]
    public void A_tint_of_the_list_or_automatic_is_valid(GameTint? tint)
    {
        _validator.Validate(new SetGameTintCommand(Guid.NewGuid(), tint)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_number_outside_the_list_is_refused()
    {
        _validator.Validate(new SetGameTintCommand(Guid.NewGuid(), (GameTint)42)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_missing_game_id_is_refused()
    {
        _validator.Validate(new SetGameTintCommand(Guid.Empty, GameTint.Bosco)).IsValid.Should().BeFalse();
    }
}
