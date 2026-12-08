using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Decisions;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4610 — the prompts <see cref="BotPlayerAgent"/> answers through
/// <see cref="BaselineAnswers"/>. For each, the baseline answer is the bot's
/// answer: it is pinned here, asked through a decisions channel, which must
/// find it allowed and take no fallback. The picks that read nothing about the
/// game are tracked in #5103.
/// </summary>
public class BotBaselinePromptTests
{
    private readonly BotTestScenario _s = new();
    private readonly DecisionChannel _channel = DecisionChannel.OfNoGame();
    private readonly IPlayerAgent _bot;
    private readonly Creature _first;
    private readonly Creature _second;
    private readonly Creature _third;

    public BotBaselinePromptTests()
    {
        _bot = _channel.Through(_s.Self, new BotPlayerAgent(_s.Self, new BotConfig("Burn")));
        _first = _s.AddCreatureToBattlefield(_s.Self, "First", 2, 2);
        _second = _s.AddCreatureToBattlefield(_s.Self, "Second", 2, 2);
        _third = _s.AddCreatureToBattlefield(_s.Self, "Third", 2, 2);
    }

    private ICard[] Cards => [_first, _second, _third];

    private void TheAnswerWasAllowed()
    {
        _channel.Asked.Should().BePositive();
        _channel.IllegalAnswers(SeatKind.Bot).Should().Be(0);
        _channel.FallbacksTaken.Should().Be(0);
    }

    [Fact]
    public async Task APlayer_TheOnlyOneOffered()
    {
        (await _bot.ChoosePlayerAsync(_s.Context, [_s.Opponent], "choose an opponent"))
            .Should().BeSameAs(_s.Opponent);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task DamageDivision_SplitEvenly()
    {
        (await _bot.ChooseDamageDivisionAsync(_s.Context, _first, 5, [_second, _third]))
            .Should().Equal(3, 2);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task CombatDamage_LethalToEachInOrder()
    {
        var choice = new CombatDamageChoice(
            _first, 5, [new CombatDamageRecipient(_second, 2), new CombatDamageRecipient(_third, 2)], Trample: false);

        (await _bot.ChooseCombatDamageAssignmentAsync(_s.Context, choice))
            .Should().Equal(CombatDamageAssignment.DefaultDivision(choice));
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task AColour_White()
    {
        (await _bot.ChooseColorAsync(_s.Context, "a colour", ManaColor.Red)).Should().Be(ManaColor.White);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task RevealFromHand_TheFirstMatch()
    {
        (await _bot.ChooseRevealCardFromHandAsync(_s.Context, Cards, "a creature card"))
            .Should().BeSameAs(_first);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task ACardName_TheTopSuggestion()
    {
        var request = new CardNameRequest("a card name", ["Lightning Bolt", "Mountain"], NonlandOnly: false, "Pithing Needle");

        (await _bot.ChooseCardNameAsync(_s.Context, request)).Should().Be("Lightning Bolt");
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task ReplacementOrder_AsOffered()
    {
        (await _bot.ChooseReplacementOrderAsync(_s.Context, ["one then two", "two then one"])).Should().Be(0);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task ExploreAndClash_KeepTheCardOnTop()
    {
        (await _bot.ChooseExploreKeepOnTopAsync(_s.Context, _first, _second)).Should().BeTrue();
        (await _bot.ChooseClashTopOrBottomAsync(_s.Context, _second)).Should().BeTrue();
        TheAnswerWasAllowed();
    }

    [Theory]
    [InlineData(BotIntent.Draw, true)]
    [InlineData(BotIntent.LoseLife, false)]
    [InlineData(BotIntent.None, true)]
    public async Task YesOrNoAndMay_GoByTheIntent(BotIntent intent, bool yes)
    {
        (await _bot.ChooseYesNoAsync("Do it?", intent)).Should().Be(yes);
        (await _bot.ChooseOptionalAsync("Do it?", intent, "A Card")).Should().Be(yes);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task ACardFromHandBattlefieldOrPile_TheFirst()
    {
        (await _bot.ChooseFromHandAsync(_s.Self, Cards, BotIntent.None)).Should().BeSameAs(_first);
        (await _bot.ChooseFromBattlefieldAsync(_s.Self, Cards, BotIntent.None)).Should().BeSameAs(_first);
        (await _bot.ChooseFromPileAsync(_s.Self, Cards, "a pile", BotIntent.None)).Should().BeSameAs(_first);
        (await _bot.ChooseOptionalFromPileAsync(_s.Self, Cards, "a pile", BotIntent.None)).Should().BeSameAs(_first);
        TheAnswerWasAllowed();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARevealedCard_TheFirstEligible_AlsoWhereItIsOptional(bool optional)
    {
        (await _bot.ChooseFromRevealedAsync(_s.Context, Cards, [_second, _third], optional, "a creature card"))
            .Should().BeSameAs(_second);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task OrderFromHand_AsOffered()
    {
        (await _bot.ChooseAndOrderFromHandAsync(_s.Self, Cards, 2, BotIntent.None)).Should().Equal(_first, _second);
        TheAnswerWasAllowed();
    }

    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(2, 2, 2)]
    public async Task SacrificeSubset_TheFewestRequired_AtLeastOne(int min, int max, int given)
    {
        (await _bot.ChooseSubsetToSacrificeAsync(_s.Context, Cards, min, max))
            .Should().Equal(Cards.Take(given));
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task SplitIntoPiles_OneCardThenTheRest()
    {
        var (one, two) = await _bot.SplitIntoPilesAsync(_s.Context, Cards);

        one.Should().Equal(_first);
        two.Should().Equal(_second, _third);
        TheAnswerWasAllowed();
    }

    [Fact]
    public async Task APile_TheFirst()
    {
        (await _bot.ChoosePileAsync(_s.Context, [_first], [_second], "choose a pile")).Should().Be(0);
        TheAnswerWasAllowed();
    }

    /// <summary>A prompt newly forwarded to the baseline needs a decision, and a test above.</summary>
    [Fact]
    public void EveryPromptTheBotLeavesToTheBaseline_IsDecided()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Bot", "BotPlayerAgent.cs"));

        Regex.Matches(source, @"BaselineAnswers\.(\w+)Async\(this").Select(m => m.Groups[1].Value)
            .Should().BeEquivalentTo(
                "ChoosePlayer", "ChooseDamageDivision", "ChooseCombatDamageAssignment", "ChooseColor",
                "ChooseRevealCardFromHand", "ChooseCardName", "ChooseReplacementOrder", "ChooseExploreKeepOnTop",
                "ChooseClashTopOrBottom", "ChooseYesNo", "ChooseOptional", "ChooseFromHand",
                "ChooseAndOrderFromHand", "ChooseFromBattlefield", "ChooseSubsetToSacrifice", "SplitIntoPiles",
                "ChoosePile", "ChooseFromPile", "ChooseOptionalFromPile", "ChooseFromRevealed");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output.");
    }
}
