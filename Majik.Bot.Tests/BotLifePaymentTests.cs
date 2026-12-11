using FluentAssertions;
using Majik.Bot;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Zones;

namespace Majik.Bot.Tests;

/// <summary>
/// #3925 — CR 119.4 lets a player pay their last life, and they then lose
/// (CR 704.5a). The bot accepts a "pay N life" offer only when it survives it.
/// </summary>
public sealed class BotLifePaymentTests
{
    [Theory]
    [InlineData(20, true)]
    [InlineData(3, true)]
    [InlineData(2, false)] // paying 2 at 2 life loses the game
    [InlineData(1, false)]
    public async Task ShockLandOffer_IsDeclined_WhenPayingWouldLose(int life, bool pays)
    {
        var game = new TestGame(alice: new(Life: life));
        var self = game.Alice;
        var agent = new BotPlayerAgent(self, new BotConfig("Burn"));

        var answer = await agent.ChooseYesNoAsync(null, "Pay 2 life for Sacred Foundry to enter untapped?", "Sacred Foundry");

        answer.Should().Be(pays);
    }

    [Fact]
    public async Task AYesNoThatIsNotAPayment_IsStillAccepted()
    {
        var agent = new BotPlayerAgent(new TestGame(alice: new(Life: 1)).Alice, new BotConfig("Burn"));
        (await agent.ChooseYesNoAsync(null, "Search your library for a basic land card?", null)).Should().BeTrue();
    }

    /// <summary>The rule is the same for every seat (CR 119.4); the bot's
    /// refusal is its own policy over the engine's offers.</summary>
    [Theory]
    [InlineData(20, false)]
    [InlineData(8, false)]
    [InlineData(7, true)]  // paying 7 at 7 life loses the game
    public void Griselbrand_PayingSevenLife_IsLegal_TheBotRefusesItOnlyWhenLethal(int life, bool refuses)
    {
        var game = new TestGame(alice: new(Life: life));
        var self = game.Alice;
        var griselbrand = Majik.Core.CardData.Factories.GriselbrandFactory.Create(self);
        var ability = griselbrand.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single();
        var action = new Majik.Core.Players.Agents.PriorityAction.ActivateAbility(ability, Array.Empty<object>());

        Majik.Core.Rules.LifePayment.CanPay(self, 7).Should().BeTrue("CR 119.4: the rule does not depend on who is seated");
        Majik.Core.Players.Agents.BotLifePolicy.LifePaidBy(action).Should().Be(7);
        Majik.Core.Players.Agents.BotLifePolicy.Refuses(action, self).Should().Be(refuses);
    }

    /// <summary>CR 107.4f, 602.2b (#5452) — an activation's Phyrexian pip costs
    /// the bot life only when its mana can't pay it.</summary>
    [Theory]
    [InlineData(20, false, false)]
    [InlineData(2, false, true)]  // its last 2 life
    [InlineData(2, true, false)]  // the Mountain pays
    public void APhyrexianActivation_IsRefused_OnlyWhenTheLifeItNeedsIsLethal(int life, bool mountain, bool refuses)
    {
        using var game = new TestGame(alice: new(Life: life));
        var eater = game.Place(game.Alice, "Immolating Souleater");
        if (mountain) game.Place(game.Alice, "Mountain");
        var ability = eater.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single();

        BotLifePolicy.Refuses(new PriorityAction.ActivateAbility(ability, Array.Empty<object>()), game.Alice)
            .Should().Be(refuses);
    }

    /// <summary>CR 107.4h (#5451) — the bot pays {S} from its snow land and the
    /// generic part from the other.</summary>
    [Theory]
    [InlineData("Snow-Covered Forest", "Forest")]
    [InlineData("Forest", "Snow-Covered Forest")]
    public async Task TheBot_PaysSnowFromItsSnowSource(string first, string second)
    {
        using var game = new TestGame();
        game.Place(game.Alice, first);
        game.Place(game.Alice, second);
        var request = TestPayments.Request(game.Alice, "{1}{S}");
        var bot = new HeuristicBotAgent();
        var context = new Majik.Core.Game.GameContext(game.Alice, game.Players.ToList(), game.Alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, game.Services.Stack);

        var answer = await bot.ChoosePaymentAsync(context, request);

        request.Check(answer).Should().BeNull("the bot's payment pays");
        answer.Plan!.Assignments.Single(a => a.Pays == Majik.Core.Payments.CostSymbol.Snow).Unit.Snow.Should().BeTrue();
    }

    private static Majik.Core.Cards.Land Basic(Player p, string name)
    {
        return (Majik.Core.Cards.Land)p.Game!.Place(p, p.Game.CreateCard(p, name), ZoneType.Battlefield);
    }

    private static Majik.Core.Players.Agents.PriorityAction.CastSpell Cast(Player p, string name)
    {
        var card = p.Game!.Place(p, p.Game.CreateCard(p, name), ZoneType.Hand);
        return new Majik.Core.Players.Agents.PriorityAction.CastSpell(card, Array.Empty<object>());
    }

    /// <summary>
    /// #3885 review — the bot's life policy counts the Phyrexian life its
    /// payment would need (CR 107.4f, 119.4): the fewest pips its mana cannot
    /// pay, 2 life each. At exactly that life the cast is refused before it is
    /// tried; the payment itself never pays a lethal split left to it, so the
    /// cast was reversed before (Prowess seed 30 at 2 life, Rhinos seed 25 at 4).
    /// </summary>
    [Theory]
    [InlineData("Gut Shot", 2, 0, true)]      // {R/P}: 2 life at 2
    [InlineData("Gut Shot", 3, 0, false)]
    [InlineData("Gut Shot", 2, 1, false)]     // a Mountain pays {R}
    [InlineData("Dismember", 4, 1, true)]     // {1}{B/P}{B/P}: 4 life at 4
    [InlineData("Dismember", 5, 1, false)]
    public void PhyrexianCast_AtExactlyTheLifeNeeded_IsRefused(string spell, int life, int mountains, bool refuses)
    {
        var game = new TestGame(alice: new(Life: life));
        var self = game.Alice;
        var opponent = game.Bob;
        for (var i = 0; i < mountains; i++) Basic(self, "Mountain");
        var cast = Cast(self, spell);

        var needed = Majik.Core.Players.Agents.BotLifePolicy.PhyrexianLifeNeeded(cast, self, new[] { self, opponent });
        Majik.Core.Players.Agents.BotLifePolicy.Refuses(cast, self, new[] { self, opponent }).Should().Be(refuses,
            $"the payment would need {needed} life at {life} life");
    }

    [Fact]
    public void PhyrexianCast_LifeNeeded_IsTheFewestPipsTheManaCannotPay()
    {
        var game = new TestGame();
        var self = game.Alice;
        Basic(self, "Swamp");
        Basic(self, "Mountain");
        var cast = Cast(self, "Dismember");

        Majik.Core.Players.Agents.BotLifePolicy.PhyrexianLifeNeeded(cast, self, new[] { self })
            .Should().Be(2, "the Mountain pays {1}, the Swamp one {B/P}, life the other");
    }

    /// <summary>
    /// #3885 review — the bot's chosen sources for a Phyrexian cost are
    /// checked by the engine's resolver: sources that cannot pay are replaced
    /// by auto-pay (here the Mountain pays {R/P}), never sent as they are.
    /// </summary>
    [Fact]
    public async Task BotSources_ThatCannotPayAPhyrexianCost_AreReplacedByAutoPay()
    {
        var scenario = new Helpers.BotTestScenario();
        var forest = Basic(scenario.Self, "Forest");
        Basic(scenario.Self, "Mountain");
        var agent = new BotPlayerAgent(scenario.Self, new PickStrategy([forest]));

        var answer = await agent.ChoosePaymentAsync(scenario.Context, Majik.TestSupport.TestPayments.Request(scenario.Self, "{R/P}"));

        Majik.TestSupport.TestPayments.SourcesOf(answer, scenario.Self).Should().BeEmpty("a Forest cannot pay {R/P}; auto-pay pays it with the Mountain");
        // An empty answer is auto-pay: the engine picks the sources.
        var resolver = new Majik.Core.Costs.ManaPaymentResolver();
        resolver.TryAutoSelectSources(scenario.Self, Majik.Core.ValueObjects.ManaCost.Parse("{R/P}"), out var paid).Should().BeTrue();
        Majik.TestSupport.ResolverPayments.Pay(resolver, scenario.Self, Majik.Core.ValueObjects.ManaCost.Parse("{R/P}"), paid.Sources).Should().BeTrue();
        scenario.Self.LifeTotal.Should().Be(20, "mana pays the pip when the sources can");
    }

    [Fact]
    public async Task BotSources_ThatPay_AreKept()
    {
        var scenario = new Helpers.BotTestScenario();
        var mountain = Basic(scenario.Self, "Mountain");
        Basic(scenario.Self, "Mountain");
        var agent = new BotPlayerAgent(scenario.Self, new PickStrategy([mountain]));

        var answer = await agent.ChoosePaymentAsync(scenario.Context, Majik.TestSupport.TestPayments.Request(scenario.Self, "{R/P}"));

        Majik.TestSupport.TestPayments.SourcesOf(answer, scenario.Self).Should().Equal(mountain);
    }

    /// <summary>The live heuristic, except that it names
    /// <paramref name="sources"/> for every mana payment.</summary>
    private sealed class PickStrategy(IReadOnlyList<Majik.Core.Cards.ICard> sources) : IBotStrategy
    {
        private readonly Majik.Bot.Heuristic.HeuristicStrategy _h = new(new BotConfig(ArchetypeName: "Burn"));

        public Majik.Core.Players.Agents.PriorityAction PickPriorityAction(Majik.Core.Game.GameContext ctx, Player self) => _h.PickPriorityAction(ctx, self);
        public MulliganDecision PickMulligan(IReadOnlyList<Majik.Core.Cards.ICard> hand, int mulligansTaken) => _h.PickMulligan(hand, mulligansTaken);
        public IReadOnlyList<Majik.Core.Cards.ICard> PickCardsToBottom(IReadOnlyList<Majik.Core.Cards.ICard> hand, int countToBottom) => _h.PickCardsToBottom(hand, countToBottom);
        public IReadOnlyList<object> PickTargets(Majik.Core.Game.GameContext ctx, Player self, TargetRequest request) => _h.PickTargets(ctx, self, request);
        public int PickX(Majik.Core.Game.GameContext ctx, Player self) => _h.PickX(ctx, self);
        public int PickMode(Majik.Core.Game.GameContext ctx, Player self, IReadOnlyList<string> modes) => _h.PickMode(ctx, self, modes);
        public IReadOnlyList<Majik.Core.Cards.ICard> PickMana(Majik.Core.Game.GameContext ctx, Player self, Majik.Core.ValueObjects.ManaCost cost) => sources;
        public CombatPlan PickAttackers(Majik.Core.Game.GameContext ctx, Player self, IReadOnlyList<Majik.Core.Cards.Permanent> eligible) => _h.PickAttackers(ctx, self, eligible);
        public BlockPlan PickBlockers(Majik.Core.Game.GameContext ctx, Player self, IReadOnlyList<Majik.Core.Cards.Permanent> attackers, IReadOnlyList<Majik.Core.Cards.Permanent> eligible) => _h.PickBlockers(ctx, self, attackers, eligible);
        public IReadOnlyList<Majik.Core.Abilities.ITriggeredAbility> OrderTriggers(Majik.Core.Game.GameContext ctx, IReadOnlyList<Majik.Core.Abilities.ITriggeredAbility> mine) => _h.OrderTriggers(ctx, mine);
        public Majik.Core.Keywords.ScryAction.ScryDecision PickScry(Majik.Core.Game.GameContext? ctx, Player self, IReadOnlyList<Majik.Core.Cards.ICard> peeked) => _h.PickScry(ctx, self, peeked);
        public Majik.Core.Keywords.SurveilAction.SurveilDecision PickSurveil(Majik.Core.Game.GameContext? ctx, Player self, IReadOnlyList<Majik.Core.Cards.ICard> peeked) => _h.PickSurveil(ctx, self, peeked);
        public Majik.Core.Cards.ICard? PickLibraryCard(Majik.Core.Game.GameContext? ctx, Player self, IReadOnlyList<Majik.Core.Cards.ICard> candidates, string kindLabel) => _h.PickLibraryCard(ctx, self, candidates, kindLabel);
    }
}
