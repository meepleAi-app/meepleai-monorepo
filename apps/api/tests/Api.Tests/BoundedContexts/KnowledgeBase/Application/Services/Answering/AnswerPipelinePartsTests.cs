using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Services;
using Api.SharedKernel.Domain.Enums;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #4168 (ADR-095 D3): i pezzi della pipeline di risposta che hanno una regola propria — la lingua,
/// il prompt, la lettura del profilo, il controllo all'avvio. L'effetto di ogni campo del profilo
/// sulla risposta vera è in <c>AgentProfileFieldEffectTests</c>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4168")]
public sealed class AnswerPipelinePartsTests
{
    private readonly LanguageDetectionService _detector = new(NullLogger<LanguageDetectionService>.Instance);

    // ─── Rilevamento con certezza ───────────────────────────────────────────────

    [Theory]
    [InlineData("Setup?")]
    [InlineData("Catan?")]
    [InlineData("")]
    public void Detect_TooShortOrEmpty_IsNotConfident(string text)
    {
        _detector.Detect(text).IsConfident.Should().BeFalse();
    }

    [Theory]
    [InlineData("Quante carte pesca ogni giocatore durante la preparazione della partita?", "it")]
    [InlineData("How many cards does each player draw when the game starts?", "en")]
    [InlineData("Wie viele Karten zieht jeder Spieler, wenn das Spiel beginnt?", "de")]
    public void Detect_AClearSentence_IsConfident(string text, string language)
    {
        _detector.Detect(text).Should().Be(new LanguageDetection(language, IsConfident: true));
    }

    [Fact]
    public async Task DetectLanguageAsync_KeepsItsAnswer_ForTheSameText()
    {
        const string text = "Quante carte pesca ogni giocatore durante la preparazione della partita?";

        (await _detector.DetectLanguageAsync(text)).Should().Be(_detector.Detect(text).Language);
    }

    // ─── Lingua della risposta ──────────────────────────────────────────────────

    [Fact]
    public void Resolve_AConfidentDetection_WinsOverAcceptLanguage()
    {
        var language = AnswerLanguageResolver.Resolve(
            _detector, "Quante carte pesca ogni giocatore durante la preparazione della partita?", "en-US,en;q=0.9");

        language.Should().Be(new AnswerLanguage("it", AnswerLanguageSource.Detected));
    }

    [Theory]
    [InlineData("it-IT,it;q=0.9,en;q=0.8", "it")]
    [InlineData("en;q=0.5, de;q=0.9", "de")]
    [InlineData("pt-BR,fr;q=0.7", "fr")]
    [InlineData("FR", "fr")]
    public void Resolve_AShortQuestion_UsesTheBestSupportedAcceptLanguage(string header, string expected)
    {
        AnswerLanguageResolver.Resolve(_detector, "Setup?", header)
            .Should().Be(new AnswerLanguage(expected, AnswerLanguageSource.AcceptLanguage));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pt-BR,ja;q=0.8")]
    [InlineData(";;;q=abc")]
    public void Resolve_AShortQuestion_WithoutAUsableHeader_KeepsTheDetectorDefault(string? header)
    {
        AnswerLanguageResolver.Resolve(_detector, "Setup?", header)
            .Should().Be(new AnswerLanguage("en", AnswerLanguageSource.DetectedUncertain));
    }

    [Fact]
    public void Resolve_AShortQuestion_PrefersTheLanguageTheClientAsksFor_OverAcceptLanguage()
    {
        AnswerLanguageResolver.Resolve(_detector, "Setup?", "en-US", requestedLanguage: "IT")
            .Should().Be(new AnswerLanguage("it", AnswerLanguageSource.Requested));
    }

    [Fact]
    public void Resolve_AConfidentDetection_WinsOverTheRequestedLanguage()
    {
        AnswerLanguageResolver.Resolve(
                _detector, "How many cards does each player draw when the game starts?", null, requestedLanguage: "it")
            .Should().Be(new AnswerLanguage("en", AnswerLanguageSource.Detected));
    }

    [Fact]
    public void Resolve_AnUnsupportedRequestedLanguage_FallsBackToAcceptLanguage()
    {
        AnswerLanguageResolver.Resolve(_detector, "Setup?", "de-DE", requestedLanguage: "pt")
            .Should().Be(new AnswerLanguage("de", AnswerLanguageSource.AcceptLanguage));
    }

    // ─── Prompt ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(CitationStyle.PageReferencesInText, "[2]")]
    [InlineData(CitationStyle.StructuredEvents, "Do not add source markers")]
    public void BuildAcrossGames_TheCitationStyleDecidesTheSourceMarkers(CitationStyle style, string expected)
    {
        var content = AgentProfileContent.Create(
            "MeepleAI", "d", "p", "deepseek-flash", null, 0.3m, 1500, style,
            new Dictionary<string, string> { ["en"] = "EN prompt" }, "en", 20, 5, 0.55m, 0.7m, 0.3m, true,
            Enum.GetValues<DocumentCategory>(),
            Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects.SessionAssistantSettings.Disabled,
            AgentProfileContent.NoIntentInstructions);

        var prompt = AnswerPromptBuilder.BuildAcrossGames(content, "en", "[1] [Source: Document d1, Page 3]\ntext", "q?", hasProtectedSources: true);

        prompt.SystemPrompt.Should().StartWith("EN prompt");
        prompt.SystemPrompt.Should().Contain(expected);
        prompt.SystemPrompt.Should().Contain(AnswerPromptBuilder.ProtectedSourcesInstruction);
        prompt.UserPrompt.Should().StartWith("CONTEXT FROM YOUR GAME LIBRARY:\n[1] [Source: Document d1, Page 3]");
    }

    [Fact]
    public void BuildAcrossGames_ForbidsPageReferences_TheLibraryPageCannotLinkThem()
    {
        // Nel browser il modello scriveva «[2, Pagina 3]»: il prompt del profilo chiede le pagine fra
        // parentesi, l'istruzione cross-game i marcatori [N]. La pagina collega solo [N] e [N,M].
        AnswerPromptBuilder.NumberedCitationInstruction(CitationStyle.PageReferencesInText)
            .Should().Contain("never write [Page N]").And.Contain("Never put page numbers inside the brackets");
    }

    [Fact]
    public void BuildAcrossGames_WithoutProtectedSources_AsksForNoParaphrase()
    {
        var prompt = AnswerPromptBuilder.BuildAcrossGames(Content(), "it", "ctx", "q?", hasProtectedSources: false);

        prompt.SystemPrompt.Should().NotContain(AnswerPromptBuilder.ProtectedSourcesInstruction);
        prompt.SystemPrompt.Should().EndWith(AnswerPromptBuilder.AnswerLanguageInstruction("it"));
    }

    [Fact]
    public void Build_WithAHouseRule_AuthorisesItAndPutsItBeforeTheContext()
    {
        var prompt = AnswerPromptBuilder.Build(
            Content(), "en", "[Page 3] text", "Who starts?", null, null, false,
            houseRule: "The youngest player starts.");

        prompt.SystemPrompt.Should().Contain(AnswerPromptBuilder.HouseRuleInstruction);
        prompt.UserPrompt.Should().StartWith("[House Rule for this group]\nThe youngest player starts.\n\nCONTEXT FROM RULEBOOK:");
    }

    // ─── Segni di pagina nella chat del gioco (#5408) ───────────────────────────

    /// <summary>The marker the profile's style asks for, and the one the verified rules asked to cite.</summary>
    private const string PageMarkerExample = "for example [Page 3]";
    private const string CiteVerifiedRulesPage = "cite its [Page N]";

    private static AgentProfileContent ContentWith(CitationStyle style) =>
        AgentProfileContent.Create(
            "MeepleAI", "d", "p", "deepseek-flash", null, 0.3m, 1500, style,
            // The seed's prompt ends asking for the marker: the instruction must say it wins over that.
            new Dictionary<string, string> { ["en"] = "EN prompt. Always cite the page number in brackets, e.g. [Page 3]." },
            "en", 20, 5, 0.55m, 0.7m, 0.3m, true,
            Enum.GetValues<DocumentCategory>(),
            Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects.SessionAssistantSettings.Disabled,
            AgentProfileContent.NoIntentInstructions);

    [Theory]
    [InlineData(CitationStyle.PageReferencesInText)]
    [InlineData(CitationStyle.StructuredEvents)]
    public void Build_WithReferencesAttached_ForbidsPageMarkers_WhateverTheStyleOfTheProfile(CitationStyle style)
    {
        var prompt = AnswerPromptBuilder.Build(
            ContentWith(style), "it", "[Page 3] text", "Chi inizia?", "concise", null, hasVerifiedRules: false,
            referencesAttached: true);

        prompt.SystemPrompt.Should().Contain(AnswerPromptBuilder.AttachedReferencesInstruction);
        AnswerPromptBuilder.AttachedReferencesInstruction.Should().Contain("even if asked elsewhere",
            "the profile's own prompt asks for [Page 3], and the instruction must say it wins");
        prompt.SystemPrompt.Should().NotContain(AnswerPromptBuilder.CitationInstruction(CitationStyle.PageReferencesInText));
        prompt.SystemPrompt.Should().NotContain(AnswerPromptBuilder.CitationInstruction(CitationStyle.StructuredEvents),
            "one instruction about citing, not two that say it differently");
        // The context keeps its markers: #4819 and the passages counted in the prompt read them.
        prompt.UserPrompt.Should().Contain("[Page 3] text");
    }

    [Fact]
    public void Build_WithReferencesAttachedAndVerifiedRules_DoesNotAskToCiteTheirPage()
    {
        var prompt = AnswerPromptBuilder.Build(
            ContentWith(CitationStyle.PageReferencesInText), "it", "[Page 3] text", "Chi inizia?", "concise", null,
            hasVerifiedRules: true, referencesAttached: true);

        prompt.SystemPrompt.Should().Contain(AnswerPromptBuilder.VerifiedRulesInstructionWithoutPages);
        prompt.SystemPrompt.Should().NotContain(CiteVerifiedRulesPage);
        prompt.SystemPrompt.Should().NotContain(AnswerPromptBuilder.VerifiedRulesInstruction);
    }

    [Fact]
    public void Build_WithReferencesAttachedAndAHouseRule_KeepsBothInstructions_AndNeitherAsksForAMarker()
    {
        // From the critique of #5408: the house rule already says «never attach a [Page N]»; the two must read as one.
        var prompt = AnswerPromptBuilder.Build(
            ContentWith(CitationStyle.PageReferencesInText), "it", "[Page 3] text", "Chi inizia?", "concise", null,
            hasVerifiedRules: true, houseRule: "Inizia il più giovane.", referencesAttached: true);

        prompt.SystemPrompt.Should().Contain(AnswerPromptBuilder.AttachedReferencesInstruction)
            .And.Contain(AnswerPromptBuilder.HouseRuleInstruction);
        prompt.SystemPrompt.Should().NotContain(PageMarkerExample).And.NotContain(CiteVerifiedRulesPage);
    }

    [Theory]
    [InlineData(CitationStyle.PageReferencesInText)]
    [InlineData(CitationStyle.StructuredEvents)]
    public void Build_WithoutReferencesAttached_KeepsTheStyleOfTheProfile(CitationStyle style)
    {
        // The single question (/knowledge-base/ask, /agents/qa) has no references beside the answer: the profile decides.
        var content = ContentWith(style);

        var prompt = AnswerPromptBuilder.Build(content, "it", "[Page 3] text", "Chi inizia?", "concise", null, true);

        prompt.SystemPrompt.Should().Contain(AnswerPromptBuilder.CitationInstruction(style))
            .And.Contain(AnswerPromptBuilder.VerifiedRulesInstruction)
            .And.NotContain(AnswerPromptBuilder.AttachedReferencesInstruction);
        prompt.Should().Be(AnswerPromptBuilder.Build(
            content, "it", "[Page 3] text", "Chi inizia?", "concise", null, true, referencesAttached: false));
    }

    // ─── Intento della risposta (#4404, ADR-098 §5) ──────────────────────────────

    private static AnswerPrompt BuildFor(AgentProfileContent profile, string? intent) =>
        AnswerPromptBuilder.Build(
            profile, "it", "[Page 3] Ogni giocatore pesca due carte.", "Quante carte si pescano?", "concise", null, false,
            intent: intent);

    [Fact]
    public void Build_TheSameQuestionUnderTwoIntents_GivesTwoPrompts_ThatDifferOnlyByTheSectionOfTheIntent()
    {
        // Rosso prima: oggi «auto» e «tutor» producono lo stesso prompt. Dopo, la sezione è l'unica differenza.
        var profile = Content();

        var auto = BuildFor(profile, "auto");
        var tutor = BuildFor(profile, "tutor");

        tutor.SystemPrompt.Should().NotBe(auto.SystemPrompt);
        tutor.SystemPrompt.Should().Contain(AnswerIntent.DefaultInstructionFor("tutor")!);
        auto.SystemPrompt.Should().NotContain(AnswerIntent.DefaultInstructionFor("tutor")!);
        tutor.SystemPrompt.Replace(AnswerIntent.DefaultInstructionFor("tutor")!, string.Empty, StringComparison.Ordinal)
            .Replace("\n\n", "\n", StringComparison.Ordinal)
            .Should().Be(auto.SystemPrompt.Replace("\n\n", "\n", StringComparison.Ordinal),
                "everything but the section is the answer of today");
        tutor.UserPrompt.Should().Be(auto.UserPrompt, "the intent shapes the instructions, not the question or the context");
    }

    [Fact]
    public void Build_Secca_AsksForOneLineAndTheCitation_AndOverridesTheLengthOfTheStyle()
    {
        var secca = BuildFor(Content(), "secca");

        secca.SystemPrompt.Should().Contain(AnswerIntent.DefaultInstructionFor("secca")!);
        // The default style says «at most 200 words … bullet points»: the intent comes AFTER it and says it wins.
        secca.SystemPrompt.IndexOf(AnswerIntent.DefaultInstructionFor("secca")!, StringComparison.Ordinal)
            .Should().BeGreaterThan(secca.SystemPrompt.IndexOf(ConciseStyleMarker, StringComparison.Ordinal));
    }

    [Fact]
    public void Build_Tutor_SaysItOverridesTheLengthOfTheStyle_ButNotTheRefusalNorTheWayToCite()
    {
        // #5001: the concise style asks for at most 200 words in bullet points, and teaching a rule in ordered steps
        // with an example does not fit there: the answer got truncated, which is where a continuation loses the intent.
        // The tutor now says it wins, as secca does - after the style, so the model reads it last.
        var tutor = BuildFor(Content(), "tutor");
        var instruction = AnswerIntent.DefaultInstructionFor("tutor")!;

        instruction.Should().Contain(TutorOverridesTheStyle);
        tutor.SystemPrompt.IndexOf(TutorOverridesTheStyle, StringComparison.Ordinal)
            .Should().BeGreaterThan(tutor.SystemPrompt.IndexOf(ConciseStyleMarker, StringComparison.Ordinal));
        instruction.Should().Contain("not how to cite, and not the case where the context does not contain the answer",
            "the refusal and the citation style stay with the rest of the prompt");
    }

    [Fact]
    public void Build_TutorContinuation_KeepsTheInstructionToContinue_AndTheTutorDoesNotOverrideIt()
    {
        // From the review of #5058: a tutor answer is the one most likely to be cut and continued (#4998 keeps the
        // intent on the continuation). «Overrides any length or format instruction above» must not read as «start
        // the explanation again».
        var tutor = AnswerPromptBuilder.Build(
            Content(), "it", "[Page 3] Ogni giocatore pesca due carte.", "Quante carte si pescano?", "continuation",
            "Ogni giocatore pesca", false, intent: "tutor");

        tutor.SystemPrompt.Should().Contain("Continue the previous answer from where it stopped.");
        AnswerIntent.DefaultInstructionFor("tutor").Should().Contain("not an instruction to continue a previous answer");
    }

    [Fact]
    public void Build_WithoutAnIntent_IsTheAnswerOfToday()
    {
        var profile = Content();

        BuildFor(profile, null).Should().Be(BuildFor(profile, "auto"));
    }

    [Theory]
    [InlineData("arbitro")]
    [InlineData("decisore")]
    [InlineData("stratega")]
    [InlineData("")]
    public void Build_AnIdOutsideTheList_IsTheAnswerOfToday(string intent)
    {
        var profile = Content();

        BuildFor(profile, intent).Should().Be(BuildFor(profile, "auto"));
    }

    [Fact]
    public void Build_ASectionOfTheProfile_IsWhatTheIntentAddsInsteadOfTheBuiltInOne()
    {
        var profile = Content(intents: new Dictionary<string, string> { ["tutor"] = "Teach it like a patient friend." });

        var tutor = BuildFor(profile, "tutor");

        tutor.SystemPrompt.Should().Contain("Teach it like a patient friend.");
        tutor.SystemPrompt.Should().NotContain(AnswerIntent.DefaultInstructionFor("tutor")!);
        BuildFor(profile, "secca").SystemPrompt.Should().Contain(AnswerIntent.DefaultInstructionFor("secca")!,
            "the section is per intent: secca has none in this version");
    }

    private const string ConciseStyleMarker = "Answer concisely and in a structured way";
    private const string TutorOverridesTheStyle = "This overrides any length or format instruction above";

    [Fact]
    public void Build_WithoutAStyle_AddsNoStyleInstruction()
    {
        // La domanda singola non ha mai avuto un'istruzione di stile: non la acquista con la pipeline.
        var prompt = AnswerPromptBuilder.Build(Content(), "en", "ctx", "q?", responseStyle: null, null, false);

        prompt.SystemPrompt.Should().NotContain(AnswerPromptBuilder.ResponseStyleInstruction("concise"));
        prompt.SystemPrompt.Should().NotContain(AnswerPromptBuilder.HouseRuleInstruction);
    }

    [Fact]
    public void Build_UsesThePromptOfTheAnswerLanguage_WhenTheProfileHasIt()
    {
        var prompt = AnswerPromptBuilder.Build(
            Content(prompts: new() { ["en"] = "EN prompt", ["it"] = "IT prompt" }),
            "it", "[Page 3] text", "Domanda?", null, null, hasVerifiedRules: false);

        prompt.PromptLanguage.Should().Be("it");
        prompt.SystemPrompt.Should().StartWith("IT prompt");
        prompt.SystemPrompt.Should().EndWith(AnswerPromptBuilder.AnswerLanguageInstruction("it"));
    }

    [Fact]
    public void Build_FallsBackToTheFallbackLanguagePrompt_AndStillAnswersInTheUserLanguage()
    {
        var prompt = AnswerPromptBuilder.Build(
            Content(prompts: new() { ["en"] = "EN prompt" }),
            "de", "[Page 3] text", "Frage?", null, null, hasVerifiedRules: false);

        prompt.PromptLanguage.Should().Be("en");
        prompt.SystemPrompt.Should().StartWith("EN prompt");
        prompt.SystemPrompt.Should().Contain("Write the answer in German.");
    }

    [Fact]
    public void Build_PutsContextAndQuestionInTheUserPrompt_AndTheContinuationBeforeThem()
    {
        var prompt = AnswerPromptBuilder.Build(
            Content(), "en", "[Page 3] Each player draws five cards.", "How many cards?", "continuation", "Each player", false);

        prompt.UserPrompt.Should().StartWith("PREVIOUS PARTIAL ANSWER (continue from here):\nEach player\n\n");
        prompt.UserPrompt.Should().Contain("CONTEXT FROM RULEBOOK:\n[Page 3] Each player draws five cards.");
        prompt.UserPrompt.Should().EndWith("QUESTION:\nHow many cards?\n\nANSWER:");
        prompt.SystemPrompt.Should().Contain(AnswerPromptBuilder.ResponseStyleInstruction("continuation"));
    }

    // #5247: a cut in the middle of a line left the model restarting the line or the word. The unfinished line
    // goes apart, with the request to write it again in full, so the client can replace it whole.

    [Fact]
    public void Build_ShowsTheUnfinishedLastLineApart_AndAsksToWriteItAgain()
    {
        var prompt = AnswerPromptBuilder.Build(
            Content(), "it", "[Page 3] Ogni colore completo vale 10 punti.", "Come si conta?", "continuation",
            "Punteggio finale:\n- **10 punti", false);

        prompt.UserPrompt.Should().StartWith("PREVIOUS PARTIAL ANSWER (continue from here):\nPunteggio finale:\n- **10 punti\n\n");
        prompt.UserPrompt.Should().Contain($"{AnswerPromptBuilder.UnfinishedLineHeader}\n- **10 punti\n\nCONTEXT FROM RULEBOOK:");
        prompt.SystemPrompt.Should().Contain("write that line again in full first");
    }

    [Fact]
    public void Build_APartialThatEndsWithALineBreak_HasNoUnfinishedLine()
    {
        var prompt = AnswerPromptBuilder.Build(
            Content(), "it", "[Page 3] Si mescolano le tessere.", "Come si prepara?", "continuation",
            "Setup:\n- Mescola le tessere.\n", false);

        prompt.UserPrompt.Should().NotContain(AnswerPromptBuilder.UnfinishedLineHeader);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Build_AsksToWriteTheLineAgain_OnlyUpToTheLimit(int overTheLimit, bool asked)
    {
        // Il seguito ha i token della risposta, e una risposta senza a capo è una riga sola: riscriverla intera
        // ne consumerebbe una parte grande, e il seguito si fermerebbe di nuovo vicino allo stesso punto.
        var line = new string('x', AnswerPromptBuilder.MaxUnfinishedLineToRewrite + overTheLimit);

        var prompt = AnswerPromptBuilder.Build(
            Content(), "it", "[Page 3] Ogni giocatore pesca.", "Come si pesca?", "continuation", "Setup:\n" + line, false);

        prompt.UserPrompt.Contains(AnswerPromptBuilder.UnfinishedLineHeader, StringComparison.Ordinal).Should().Be(asked);
        prompt.UserPrompt.Should().StartWith($"PREVIOUS PARTIAL ANSWER (continue from here):\nSetup:\n{line}\n\n");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Build_AsksToWriteTheLineAgain_OnlyIfItLeavesMostOfTheBudget(int overTheBudget, bool asked)
    {
        // Sullo stack, con un profilo a 60 token, una riga di 215 caratteri da riscrivere ha consumato tutto il
        // seguito: il modello si è fermato mentre la ripeteva ancora, e «Continua» non ha aggiunto niente. Una riga
        // lunga in caratteri al più quanto il budget in token ne costa circa un terzo.
        const int budget = 60;
        var line = new string('x', budget + overTheBudget);

        var prompt = AnswerPromptBuilder.Build(
            Content(maxResponseTokens: budget), "it", "[Page 3] Ogni giocatore pesca.", "Come si pesca?", "continuation",
            "Setup:\n" + line, false);

        prompt.UserPrompt.Contains(AnswerPromptBuilder.UnfinishedLineHeader, StringComparison.Ordinal).Should().Be(asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Build_AuthorisesTheVerifiedRules_OnlyWhenThereAreSome(bool hasVerifiedRules)
    {
        var prompt = AnswerPromptBuilder.Build(Content(), "en", "ctx", "q?", null, null, hasVerifiedRules);

        prompt.SystemPrompt.Contains(AnswerPromptBuilder.VerifiedRulesInstruction, StringComparison.Ordinal)
            .Should().Be(hasVerifiedRules);
    }

    [Fact]
    public void ResponseStyle_Concise_DoesNotTalkAboutCitations()
    {
        // Prima della pipeline lo stile «concise» diceva di non citare le pagine, contraddicendo
        // lo stile delle citazioni del profilo: ora le citazioni le decide solo il profilo.
        AnswerPromptBuilder.ResponseStyleInstruction(null).Should().NotContainAny("page", "cite", "citation");
    }

    // ─── Lettura del profilo e controllo all'avvio ──────────────────────────────

    [Fact]
    public async Task Reader_WithoutAProfile_ThrowsTheExplicitError()
    {
        var repository = new Mock<IAgentProfileRepository>();
        repository.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync((AgentProfile?)null);

        var act = () => new PublishedAgentProfileReader(repository.Object).GetAsync(CancellationToken.None);

        await act.Should().ThrowAsync<AgentProfileNotPublishedException>();
    }

    [Fact]
    public async Task Reader_ReturnsThePublishedVersion_NotTheDraft()
    {
        var profile = AgentProfile.CreateWithPublishedVersion(Content(temperature: 0.3m));
        profile.CreateDraft(Content(temperature: 0.9m));
        var repository = new Mock<IAgentProfileRepository>();
        repository.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(profile);

        var published = await new PublishedAgentProfileReader(repository.Object).GetAsync(CancellationToken.None);

        published.VersionId.Should().Be(profile.Published.Id);
        published.VersionNumber.Should().Be(1);
        published.Content.Temperature.Should().Be(0.3m);
    }

    [Fact]
    public async Task StartupCheck_WithoutAProfile_LogsAnError()
    {
        var repository = new Mock<IAgentProfileRepository>();
        repository.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync((AgentProfile?)null);
        var logger = new Mock<ILogger>();

        var ok = await AgentProfileStartupCheck.LogIfMissingAsync(repository.Object, logger.Object);

        ok.Should().BeFalse();
        logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(AgentProfileNotPublishedException.Code)),
            It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task StartupCheck_WithAProfile_DoesNotLogAnError()
    {
        var repository = new Mock<IAgentProfileRepository>();
        repository.Setup(r => r.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(AgentProfile.CreateWithPublishedVersion(Content()));
        var logger = new Mock<ILogger>();

        var ok = await AgentProfileStartupCheck.LogIfMissingAsync(repository.Object, logger.Object);

        ok.Should().BeTrue();
        logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    private static AgentProfileContent Content(
        Dictionary<string, string>? prompts = null, decimal temperature = 0.3m,
        IReadOnlyDictionary<string, string>? intents = null, int maxResponseTokens = 1500) =>
        AgentProfileContent.Create(
            "MeepleAI",
            "Test profile",
            "a precise board game rules assistant",
            "deepseek-flash",
            "meta-llama/llama-3.3-70b-instruct",
            temperature,
            maxResponseTokens,
            CitationStyle.PageReferencesInText,
            prompts ?? new Dictionary<string, string> { ["en"] = "EN prompt" },
            "en",
            20,
            5,
            0.55m,
            0.7m,
            0.3m,
            true,
            Enum.GetValues<DocumentCategory>(),
            Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects.SessionAssistantSettings.Disabled,
            intentInstructions: intents ?? AgentProfileContent.NoIntentInstructions);
}
