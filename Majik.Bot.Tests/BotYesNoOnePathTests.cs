using FluentAssertions;
using Majik.Bot.Search;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #5179 — a yes or no gets one answer from the bot and from its search,
/// whatever the reason it is asked for and whichever prompt method carries it.
/// </summary>
public sealed class BotYesNoOnePathTests
{
    private const string ShockOffer = "Pay 2 life for Sacred Foundry to enter untapped?";

    private static IPlayerAgent[] Bots(BotTestScenario s) =>
        [new BotPlayerAgent(s.Self, new BotConfig("Burn")), new SearchAgent(s.Self)];

    /// <summary>The answers to one question: as a decision record under each
    /// plain yes-or-no reason, and through each prompt method that can carry it.</summary>
    private static async Task<List<bool>> EveryWayAsync(
        BotTestScenario s, IPlayerAgent bot, string question, BotIntent intent)
    {
        var answers = new List<bool>();
        foreach (var reason in new[]
        {
            DecisionReason.May, DecisionReason.DeclarationCost, DecisionReason.CastOffer, DecisionReason.AsEnters,
        })
        {
            var record = new YesNo(s.Self, new DecisionContext(reason, question)
            {
                View = s.Context,
                Intent = intent,
                SourceName = "A Card",
            });
            answers.Add(await new AgentDecider(bot).Decide(record));
        }

        answers.Add(await bot.ChooseYesNoAsync(question, intent));
        answers.Add(await bot.ChooseOptionalAsync(question, intent, "A Card"));
        var asked = await bot.ChooseAsync(s.Context, new ChoiceRequest(
            ChoiceKind.YesNo, question, Min: 0, Max: 1, Candidates: Array.Empty<object>(),
            Intent: intent, Optional: true));
        answers.Add(asked.Count > 0);
        // The method with no intent parameter says what an unclassified question gets.
        if (intent == BotIntent.None)
            answers.Add(await bot.ChooseYesNoAsync(s.Context, question, "A Card"));
        return answers;
    }

    [Theory]
    [InlineData(20, "Mill 2 cards?", BotIntent.None, true)]
    [InlineData(20, "Draw a card?", BotIntent.Draw, true)]
    [InlineData(20, "Do the costly thing?", BotIntent.LoseLife, false)]
    [InlineData(20, ShockOffer, BotIntent.None, true)]
    [InlineData(2, ShockOffer, BotIntent.None, false)]
    [InlineData(2, "Pay 2 life to draw a card?", BotIntent.Draw, false)]
    public async Task EveryRouteAndEveryBot_GiveTheSameAnswer(int life, string question, BotIntent intent, bool yes)
    {
        var s = new BotTestScenario(selfLife: life);

        foreach (var bot in Bots(s))
        {
            (await EveryWayAsync(s, bot, question, intent))
                .Should().AllBeEquivalentTo(yes, $"{bot.GetType().Name} answers \"{question}\" ({intent}) one way");
        }
    }

    [Fact]
    public async Task EveryBot_AnswersACostOfferTheSameWay()
    {
        var s = new BotTestScenario();
        // "... unless that player pays {1}": the live bot pays a tax this small.
        var offer = PaymentOffer.OpponentBenefitsUnless(
            s.Self, ManaCost.Parse("{1}"), source: null, "the opponent draws a card");

        foreach (var bot in Bots(s))
        {
            (await bot.ChooseToPayAsync(s.Context, offer)).Should().BeTrue(bot.GetType().Name);
        }
    }

    [Fact]
    public async Task EveryBot_DeclinesAReflexiveTradeThatBuysNothing()
    {
        var s = new BotTestScenario();
        // "You may sacrifice a creature. When you do, deal damage to target
        // creature": the only creature to hit is the bot's own.
        var mine = s.AddCreatureToBattlefield(s.Self, "Mine", 2, 2);
        var trade = new ReflexiveTrade(s.Self, [mine],
            [new TargetRequest("target creature", 1, 1, new object[] { mine }, Intent: BotIntent.Removal)]);
        var offer = new ChoiceRequest(
            ChoiceKind.YesNo, "Sacrifice a creature?", Min: 0, Max: 1, Candidates: Array.Empty<object>(),
            Intent: BotIntent.Removal, Optional: true, Trade: trade);

        foreach (var bot in Bots(s))
        {
            (await bot.ChooseAsync(s.Context, offer)).Should().BeEmpty(bot.GetType().Name);
        }
    }

    [Fact]
    public async Task EveryBot_DeclinesACascadeIntoASpellThatDoesNothing()
    {
        var s = new BotTestScenario();
        s.Game.Place(s.Self, "Living End", ZoneType.Exile);
        var offer = new YesNo(s.Self, new DecisionContext(
            DecisionReason.CastOffer, "Cascade: cast Living End without paying its mana cost?")
        {
            View = s.Game.Context(s.Self),
            SourceName = "Living End",
        });

        foreach (var bot in Bots(s))
        {
            (await new AgentDecider(bot).Decide(offer)).Should().BeFalse(bot.GetType().Name);
        }
    }
}
