using System.Diagnostics;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Models;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Domain.Services;

/// <summary>
/// #5398: how long the matcher takes on an answer of the game chat. Since #5367 it runs between the last token and the
/// <c>Complete</c>, which brings the answer's message id and its references and ends the turn of the chat: the time it
/// takes is time the user waits, on a thread of the pool.
/// </summary>
/// <remarks>
/// <para>
/// The case is the one #5398 measured: five passages of about 1,200 characters and an answer of 1,200 that restates
/// them, in the same language, so no sentence of a passage is quoted exactly and every one reaches the fuzzy step; the
/// answer is longer than each passage, so the whole passages reach it too. The fuzzy step slid a window over the answer
/// and ran a full Levenshtein at every position: here 2.6 s in Release, and seconds more for a longer answer.
/// </para>
/// <para>
/// The text is made up for the test, a rulebook of an invented game and an answer like the chat's. Random words would
/// not do: with a few hundred words every long window looks like every other, which no rulebook does.
/// </para>
/// <para>
/// In <c>Category=Unit</c> on purpose: no workflow runs <c>Category=Performance</c>. The fastest of a few samples after
/// a warm-up (<see cref="BestDuration"/>) leaves out a stalled sample, not a slowdown of the whole measurement: in the
/// full unit suite, with the other classes running in the same process, it went over the budget (#5551). The class
/// runs in <see cref="TimingBudgetCollection"/>, alone.
/// </para>
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Collection(TimingBudgetCollection.Name)]
public class InlineCitationMatcherCostTests
{
    private const double BudgetMs = 200;

    private const string SetupPassage =
        "Place the harbor board in the middle of the table and put the lighthouse tile on the space marked " +
        "with the star. " +
        "Each player chooses a color and takes the twelve boats, the three warehouses and the score marker " +
        "of that color. " +
        "Shuffle the cargo deck and deal five cards to every player; keep your hand hidden from the other " +
        "players until you play a card. " +
        "Put the remaining cards face down next to the board to form the draw pile, and turn the top three " +
        "cards face up to create the market. " +
        "Every player starts with four coins, which they keep in front of them where everyone can see them. " +
        "The youngest player becomes the first harbor master and takes the brass bell, which passes to the " +
        "left at the end of each round. " +
        "Sort the weather tokens by season and place them in a column beside the board, with the calm tokens " +
        "on top. " +
        "Finally, put the score markers on the zero space of the track that runs around the edge of the " +
        "board. " +
        "If you play with two players, remove the six cargo cards that show a red anchor before shuffling " +
        "the deck, and use only the northern half of the harbor. " +
        "Keep the box lid nearby to hold the coins of the bank and the spare tokens.";

    private const string TurnPassage =
        "On your turn you take exactly two actions, chosen from sailing, loading, trading and building, and " +
        "you may take the same action twice. " +
        "To sail, move one of your boats up to three spaces along the blue routes; a boat may not end its " +
        "move on a space occupied by a boat of another player. " +
        "To load, choose a boat in a dock and place on it a cargo card from your hand whose color matches " +
        "the dock. " +
        "To trade, discard one card from your hand and take one of the face up cards of the market, then " +
        "refill the market from the draw pile. " +
        "To build, pay the coins shown on a free warehouse space next to one of your boats and place a " +
        "warehouse there. " +
        "When you have taken both actions, draw cards until you hold five again; if the draw pile runs out, " +
        "shuffle the discard pile to form a new one. " +
        "A player who cannot take any action must pass and receives one coin from the bank instead. " +
        "Remember that the harbor master always acts first in a round, and that the order of play then " +
        "continues clockwise around the table. " +
        "Actions are optional, but every action you take must be completed before the next one begins, and a " +
        "sailed boat cannot be loaded in the same action.";

    private const string WeatherPassage =
        "At the start of every round the harbor master reveals the top weather token of the current season " +
        "and applies its effect to every player. " +
        "A calm token has no effect, but a fog token prevents all boats from sailing more than one space " +
        "during that round. " +
        "When a storm token is revealed, each boat that is not in a dock is pushed one space toward the open " +
        "sea, and a boat pushed off the board returns to its owner without its cargo. " +
        "Lost cargo cards go to the discard pile and cannot be recovered by any effect. " +
        "The lighthouse protects the four spaces next to it: a boat on one of those spaces ignores storms " +
        "and fog for the whole round. " +
        "A player who owns a warehouse next to the lighthouse may also move the lighthouse tile one space " +
        "before the weather token is revealed. " +
        "When the last token of a season has been revealed, remove the empty column and move to the next " +
        "season, which brings stronger storms and fewer calm days. " +
        "The game always lasts four seasons, so you can count the tokens left to know how many rounds " +
        "remain. " +
        "A storm never damages warehouses, and the pushed boats keep the order in which they were placed on " +
        "the routes of the harbor.";

    private const string ScoringPassage =
        "You score points whenever you deliver cargo, and at the end of the game for your warehouses and " +
        "your coins. " +
        "To deliver, sail a loaded boat into a port of the matching color and place the cargo card face up " +
        "in front of you; you immediately score the value printed on the card. " +
        "A delivery of three cards of the same color in a single round earns a bonus of four points. " +
        "Each warehouse you built is worth two points at the end of the game, and three points if it stands " +
        "next to a port. " +
        "Every five coins you still hold at the end are worth one point, while leftover cards in your hand " +
        "are worth nothing. " +
        "The player with the longest chain of connected warehouses takes the merchant token, worth five " +
        "points; in case of a tie, every tied player scores three points instead. " +
        "Move your marker along the score track as soon as you gain points, so that everyone can see the " +
        "current standing. " +
        "The player with the most points wins the game; if there is still a tie, the tied player with more " +
        "delivered cards wins. " +
        "Points scored during the game are never lost, even when a later storm sinks the boat that made the " +
        "delivery, and the bonus for three cards can be earned more than once.";

    private const string EndOfTheGamePassage =
        "The game ends at the end of the round in which the last weather token of winter is revealed, or as " +
        "soon as the draw pile is empty for the second time. " +
        "When the end is triggered, finish the current round so that every player has had the same number of " +
        "turns. " +
        "Before the final scoring, each player may sail one last time with every boat that is still loaded, " +
        "ignoring the weather. " +
        "Cargo cards that are still on a boat after this last move count as half their value, rounded down. " +
        "If a player has no boats left on the board, they cannot take part in the last move but still score " +
        "their warehouses and coins. " +
        "In a game with five players, the merchant token is worth seven points instead of five, because the " +
        "harbor is more crowded. " +
        "Players who want a shorter game can agree to play only three seasons, starting from summer and " +
        "leaving spring out of the column. " +
        "The expansion rules for the pirate ships are explained in a separate booklet and should not be used " +
        "in your first game. " +
        "When you teach the game, explain the weather tokens first, because they decide how far the boats " +
        "can travel in each round of the season and how safe the harbor is.";

    private const string RestatingAnswer =
        "Here is how a round works. " +
        "At the start of every round the harbor master reveals the top weather token of the season and " +
        "applies its effect to all players. " +
        "Then, on your turn, you take two actions chosen from sailing, loading, trading and building, and " +
        "you can take the same one twice. " +
        "Sailing moves one of your boats up to three spaces on the blue routes, and you may not end on a " +
        "space with another player's boat. " +
        "Loading puts a cargo card from your hand on a boat in a dock of the same color. " +
        "After both actions you draw until you have five cards again. " +
        "You score when you sail a loaded boat into a port of the matching color: place the card face up and " +
        "score the value printed on it. " +
        "Three deliveries of the same color in one round give a bonus of four points. " +
        "Be careful with storms: every boat outside a dock is pushed one space toward the open sea, and a " +
        "boat pushed off the board goes back to its owner and loses its cargo. " +
        "Boats next to the lighthouse ignore storms and fog for the round. " +
        "At the end, each warehouse is worth two points, or three next to a port, and every five coins are " +
        "worth one point. " +
        "The longest chain of warehouses takes the merchant token, worth five points. " +
        "Good luck!";

    private static readonly IReadOnlyList<Snippet> Passages =
    [
        new(SetupPassage, "PDF:5398a000-0000-4000-8000-000000000001", 2, 0, 0.91f),
        new(TurnPassage, "PDF:5398a000-0000-4000-8000-000000000001", 4, 0, 0.88f),
        new(WeatherPassage, "PDF:5398a000-0000-4000-8000-000000000001", 6, 0, 0.84f),
        new(ScoringPassage, "PDF:5398a000-0000-4000-8000-000000000002", 1, 0, 0.80f),
        new(EndOfTheGamePassage, "PDF:5398a000-0000-4000-8000-000000000002", 3, 0, 0.77f),
    ];

    private readonly InlineCitationMatcherService _matcher = new();
    private readonly ITestOutputHelper _output;

    public InlineCitationMatcherCostTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Match_FivePassagesAndAnAnswerThatRestatesThem_StaysUnderTheBudget()
    {
        // The case is the costly one: an answer longer than every passage, and sentences that are not quoted exactly.
        RestatingAnswer.Length.Should().Be(1200);
        Passages.Should().OnlyContain(p => p.text.Length > 1100 && p.text.Length < RestatingAnswer.Length);
        var phrases = Passages.SelectMany(p => InlineCitationMatcherService.ExtractSignificantPhrases(p.text)).ToList();
        phrases.Should().NotContain(
            phrase => RestatingAnswer.Contains(phrase, StringComparison.OrdinalIgnoreCase),
            "the answer restates the passages: their sentences reach the fuzzy step");

        var fastest = BestDuration.Of(
            () =>
            {
                var clock = Stopwatch.StartNew();
                _matcher.Match(RestatingAnswer, Passages);
                return clock.Elapsed;
            },
            samples: 3);

        _output.WriteLine($"{phrases.Count} sentences in {Passages.Count} passages, answer of {RestatingAnswer.Length}: fastest {fastest.TotalMilliseconds:0.0} ms");
        fastest.TotalMilliseconds.Should().BeLessThan(
            BudgetMs,
            "the matches are found between the last token and the Complete, while the user waits; if this fails the " +
            "matcher itself became slow, because no single stalled sample can cause it (#4274, #5398)");
    }
}
