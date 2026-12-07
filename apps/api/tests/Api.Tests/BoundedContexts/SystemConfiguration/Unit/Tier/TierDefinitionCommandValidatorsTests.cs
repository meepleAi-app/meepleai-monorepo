using Api.BoundedContexts.DocumentProcessing.Infrastructure.Configuration;
using Api.BoundedContexts.SystemConfiguration.Application.Commands.Tier;
using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.BoundedContexts.SystemConfiguration.Unit.Tier;

/// <summary>
/// Issue #4212: a client that leaves <c>maxLibraryGames</c> out of the limits sends 0. The domain
/// rejects it (a library that holds nothing would block every add of the tier), but as a bare
/// <see cref="ArgumentException"/>: a 400 that names no field. The validators say which field.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SystemConfiguration")]
public sealed class TierDefinitionCommandValidatorsTests
{
    private static TierLimitsDto LimitsWithLibrary(int maxLibraryGames) =>
        TierLimitsDto.FromValueObject(TierLimits.FreeTier) with { MaxLibraryGames = maxLibraryGames };

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Create_RejectsALibraryLimitBelowOne_NamingTheField(int maxLibraryGames)
    {
        var command = new CreateTierDefinitionCommand(
            "silver", "Silver", LimitsWithLibrary(maxLibraryGames), "free");

        var result = new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "Limits.MaxLibraryGames");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Update_RejectsALibraryLimitBelowOne_NamingTheField(int maxLibraryGames)
    {
        var command = new UpdateTierDefinitionCommand(
            "free", null, LimitsWithLibrary(maxLibraryGames), null, null);

        var result = new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "Limits.MaxLibraryGames");
    }

    [Fact]
    public void Create_AcceptsALibraryLimitOfOne()
    {
        var command = new CreateTierDefinitionCommand("silver", "Silver", LimitsWithLibrary(1), "free");

        new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    /// <summary>
    /// #4387: ora il gestore applica il nome. Uno vuoto lo rifiuterebbe il dominio, ma con un 400 che
    /// non nomina il campo; il validatore lo nomina.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Update_RejectsAnEmptyDisplayName_NamingTheField(string displayName)
    {
        var command = new UpdateTierDefinitionCommand("premium", displayName, null, null, null);

        var result = new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "DisplayName");
    }

    [Fact]
    public void Update_WithANewDisplayName_IsValid()
    {
        var command = new UpdateTierDefinitionCommand("premium", "Pro", null, null, null);

        new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    /// <summary>
    /// #4387: <c>display_name</c> è <c>varchar(100)</c>. Un nome più lungo passava il validatore
    /// (200) e falliva al salvataggio, e la PUT rispondeva 500 senza nominare il campo. Prima della
    /// PR il nome veniva scartato, quindi il 500 l'aveva aperto l'applicazione del nome.
    /// </summary>
    [Fact]
    public void Update_RejectsADisplayNameLongerThanTheColumn_NamingTheField()
    {
        var command = new UpdateTierDefinitionCommand("premium", new string('a', 101), null, null, null);

        var result = new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "DisplayName");
    }

    [Fact]
    public void Update_AcceptsADisplayNameAsLongAsTheColumn()
    {
        var command = new UpdateTierDefinitionCommand("premium", new string('a', 100), null, null, null);

        new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    /// <summary>#4387: la creazione aveva lo stesso limite di 200 contro la colonna da 100.</summary>
    [Fact]
    public void Create_RejectsADisplayNameLongerThanTheColumn_NamingTheField()
    {
        var command = new CreateTierDefinitionCommand("silver", new string('a', 101), LimitsWithLibrary(1), "free");

        var result = new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "DisplayName");
    }

    [Fact]
    public void Create_AcceptsADisplayNameAsLongAsTheColumn()
    {
        var command = new CreateTierDefinitionCommand("silver", new string('a', 100), LimitsWithLibrary(1), "free");

        new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    // ── #5252: Name e LlmModelTier, quanto le colonne di tier_definitions ─────────────────────
    // `name` è varchar(50) e `llm_model_tier` varchar(20). I validatori ammettevano 100, quindi un
    // valore in mezzo passava, Postgres lo rifiutava (22001) dentro SaveChanges, e la risposta era un
    // 500 che non nominava il campo. I numeri qui sono letterali di proposito: sono le colonne, non
    // le costanti che il codice usa.

    [Fact]
    public void Create_RejectsANameLongerThanTheColumn_NamingTheField()
    {
        var command = new CreateTierDefinitionCommand(new string('n', 51), "Silver", LimitsWithLibrary(1), "free");

        var result = new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "Name")
            .Which.ErrorMessage.Should().Contain("50");
    }

    [Fact]
    public void Create_AcceptsANameAsLongAsTheColumn()
    {
        var command = new CreateTierDefinitionCommand(new string('n', 50), "Silver", LimitsWithLibrary(1), "free");

        new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    /// <summary>
    /// In modifica il nome è la chiave della rotta: uno più lungo della colonna non può esistere, e si
    /// rifiuta con lo stesso limite (422) invece di cercarlo (404). Senza questo test, togliere il
    /// limite dal validatore di modifica lasciava verde tutta la suite (revisione della PR #5257).
    /// </summary>
    [Fact]
    public void Update_RejectsANameLongerThanTheColumn_NamingTheField()
    {
        var command = new UpdateTierDefinitionCommand(new string('n', 51), null, null, null, null);

        var result = new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "Name")
            .Which.ErrorMessage.Should().Contain("50");
    }

    [Fact]
    public void Update_AcceptsANameAsLongAsTheColumn()
    {
        var command = new UpdateTierDefinitionCommand(new string('n', 50), null, null, null, null);

        new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Create_RejectsALlmModelTierLongerThanTheColumn_NamingTheField()
    {
        var command = new CreateTierDefinitionCommand("silver", "Silver", LimitsWithLibrary(1), new string('m', 21));

        var result = new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "LlmModelTier")
            .Which.ErrorMessage.Should().Contain("20");
    }

    [Fact]
    public void Create_AcceptsALlmModelTierAsLongAsTheColumn()
    {
        var command = new CreateTierDefinitionCommand("silver", "Silver", LimitsWithLibrary(1), new string('m', 20));

        new CreateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Update_RejectsALlmModelTierLongerThanTheColumn_NamingTheField()
    {
        var command = new UpdateTierDefinitionCommand("premium", null, null, new string('m', 21), null);

        var result = new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == "LlmModelTier")
            .Which.ErrorMessage.Should().Contain("20");
    }

    [Fact]
    public void Update_AcceptsALlmModelTierAsLongAsTheColumn()
    {
        var command = new UpdateTierDefinitionCommand("premium", null, null, new string('m', 20), null);

        new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Update_WithoutLimits_IsStillValid()
    {
        var command = new UpdateTierDefinitionCommand("free", null, null, "standard", null);

        new UpdateTierDefinitionCommandValidator(Options.Create(new PdfProcessingOptions())).Validate(command).IsValid.Should().BeTrue();
    }

    // #4449: a plan's PDF size is a commercial cap under the single PDF limit, never above it.
    private static readonly IOptions<PdfProcessingOptions> PdfLimit = Options.Create(new PdfProcessingOptions());

    private static TierLimitsDto LimitsWithPdfSize(long maxPdfSizeBytes) =>
        TierLimitsDto.FromValueObject(TierLimits.FreeTier) with { MaxPdfSizeBytes = maxPdfSizeBytes };

    [Fact]
    public void Create_RejectsAPdfSizeAboveThePdfLimit_NamingTheField()
    {
        var command = new CreateTierDefinitionCommand(
            "gold", "Gold", LimitsWithPdfSize(PdfLimit.Value.MaxFileSizeBytes + 1), "free");

        var result = new CreateTierDefinitionCommandValidator(PdfLimit).Validate(command);

        result.Errors.Should().ContainSingle(e => e.PropertyName == "Limits.MaxPdfSizeBytes")
            .Which.ErrorMessage.Should().Contain("100 MB");
    }

    [Fact]
    public void Update_RejectsAPdfSizeAboveThePdfLimit_NamingTheField()
    {
        var command = new UpdateTierDefinitionCommand(
            "premium", null, LimitsWithPdfSize(200L * 1024 * 1024), null, null);

        var result = new UpdateTierDefinitionCommandValidator(PdfLimit).Validate(command);

        result.Errors.Should().ContainSingle(e => e.PropertyName == "Limits.MaxPdfSizeBytes");
    }

    [Fact]
    public void Update_AcceptsAPdfSizeAtThePdfLimit()
    {
        var command = new UpdateTierDefinitionCommand(
            "premium", null, LimitsWithPdfSize(PdfLimit.Value.MaxFileSizeBytes), null, null);

        new UpdateTierDefinitionCommandValidator(PdfLimit).Validate(command).IsValid.Should().BeTrue();
    }

    [Fact]
    public void TheSeededPlans_AreValidUnderThePdfLimit()
    {
        // The premium default was 200 MB: a seeded plan the editor would then refuse to save.
        foreach (var limits in new[] { TierLimits.FreeTier, TierLimits.NormalTier, TierLimits.PremiumTier })
        {
            limits.MaxPdfSizeBytes.Should().BeLessThanOrEqualTo(PdfLimit.Value.MaxFileSizeBytes);
        }
    }
}
