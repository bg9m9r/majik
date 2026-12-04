using FluentAssertions;
using Majik.Bot.Search;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #4318 / #3899 â€” the bot does not propose a spell whose effect is empty now
/// (<see cref="SpellDefinition.WouldChangeSomething"/>, asked through
/// <see cref="EmptySpellRule"/> by <see cref="LegalActionEnumerator"/> and the
/// cascade answer), while the engine's own offer, the one a person's client
/// receives, still lists the cast (CR 601.2, 608.2b). The inventory theory is
/// the guard over every spell the class was found in: each is empty on an
/// empty board and not empty once something is there for it to act on.
/// </summary>
public class EmptySpellTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static GameContext Context(BotTestScenario s)
    {
        var resolver = SpellDefinitionResolverFactory.Create(Repo)!;
        return new GameContext(
            s.Self, new[] { s.Self, s.Opponent }, activePlayer: s.Self,
            turnNumber: 1, currentPhase: StepStateType.PreCombatMain,
            stack: s.Stack, landPlayAvailable: true)
        {
            SpellDefinitions = (card, caster) => resolver(card, caster, s.Stack),
        };
    }

    private static ICard InHand(BotTestScenario s, string name)
    {
        var entity = Repo.GetByName(name)!;
        var card = DeckCardBuilder.Build(name, s.Self, Repo, new Majik.Core.Effects.ReplacementBus(),
            new Majik.Core.Effects.ContinuousEffectsService(), triggers: null, zones: null, s.Bus,
            routeThroughNamedFactories: true);
        s.Self.Zones.Hand.AddCard(card);
        return card;
    }

    private static void AddBear(BotTestScenario s, Player p) => s.AddCreatureToBattlefield(p, "Bear", 2, 2);

    /// <summary>Card, whether it is a free cast (X = 0), what puts something in its way.</summary>
    public static IEnumerable<object[]> Inventory() => new[]
    {
        new object[] { "Pyroclasm", false, "creature" },
        new object[] { "Anger of the Gods", false, "creature" },
        new object[] { "Wrath of the Skies", false, "creature" },
        new object[] { "Shatterskull Smashing", false, "creature" },
        new object[] { "Living End", true, "graveyard" },
    };

    [Theory]
    [MemberData(nameof(Inventory))]
    public void TheSpellIsEmptyOnAnEmptyBoard_AndNotOnceItHasSomethingToAct_On(string name, bool free, string filler)
    {
        var s = new BotTestScenario();
        for (var i = 0; i < 5; i++) s.AddLandToBattlefield(s.Self, "Mountain" + i);
        var card = InHand(s, name);
        var ctx = Context(s);

        EmptySpellRule.DoesNothing(ctx, s.Self, card, free: free).Should().BeTrue($"{name} has nothing to act on");

        if (filler == "graveyard")
            s.Self.Zones.Graveyard.AddCard(new Majik.Core.Cards.Creature("Bear", "{1}", 2, 2));
        else
            AddBear(s, s.Opponent);
        EmptySpellRule.DoesNothing(ctx, s.Self, card, free: free).Should().BeFalse($"{name} has a creature to act on");
    }

    [Fact]
    public void XDamageAtZero_IsEmpty_EvenWithATarget()
    {
        var s = new BotTestScenario();
        AddBear(s, s.Opponent);
        var card = InHand(s, "Shatterskull Smashing");
        EmptySpellRule.DoesNothing(Context(s), s.Self, card, free: true).Should().BeTrue("X = 0 deals no damage");
    }

    [Fact]
    public void TheBotDoesNotProposeAnEmptySweeper_ButTheEnginesOfferStillListsIt()
    {
        var s = new BotTestScenario();
        for (var i = 0; i < 2; i++) s.AddLandToBattlefield(s.Self, "Mountain" + i);
        var pyroclasm = InHand(s, "Pyroclasm");
        var ctx = Context(s);

        OfferedPriorityActions.For(ctx, null).OfType<PriorityAction.CastSpell>()
            .Should().Contain(c => ReferenceEquals(c.Card, pyroclasm), "a person may cast a spell that does nothing");
        LegalActionEnumerator.ForPriority(ctx, s.Self).OfType<PriorityAction.CastSpell>()
            .Should().NotContain(c => ReferenceEquals(c.Card, pyroclasm));

        AddBear(s, s.Opponent);
        LegalActionEnumerator.ForPriority(ctx, s.Self).OfType<PriorityAction.CastSpell>()
            .Should().Contain(c => ReferenceEquals(c.Card, pyroclasm));
    }

    [Fact]
    public async Task TheBotDeclinesACascadeIntoAnEmptyLivingEnd_AndAcceptsOnceACreatureIsThere()
    {
        var s = new BotTestScenario();
        var bot = new BotPlayerAgent(s.Self, new BotConfig("Default", Strategy: "heuristic", RandomSeed: 1));
        var livingEnd = InHand(s, "Living End");
        s.Self.Zones.Hand.RemoveCard(livingEnd);
        s.Self.Zones.Exile.AddCard(livingEnd);
        var ctx = Context(s);
        const string Question = "Cascade: cast Living End without paying its mana cost?";

        (await bot.ChooseYesNoAsync(ctx, Question, "Living End")).Should().BeFalse();

        AddBear(s, s.Opponent);
        (await bot.ChooseYesNoAsync(ctx, Question, "Living End")).Should().BeTrue();
    }

    [Fact]
    public async Task TheCoreHeuristicAgentNeverCascadesIntoAnEmptyLivingEnd()
    {
        // #4318 — HeuristicBotAgent answers the cascade offer through its
        // intent policy (LoseLife | CostToDecline -> no), so it already declines
        // an empty cast; pinned so a change to that policy keeps declining here.
        var s = new BotTestScenario();
        var agent = new HeuristicBotAgent();
        var livingEnd = InHand(s, "Living End");
        s.Self.Zones.Hand.RemoveCard(livingEnd);
        s.Self.Zones.Exile.AddCard(livingEnd);
        var ctx = Context(s);
        IPlayerAgent asAgent = agent;

        (await asAgent.ChooseYesNoAsync(ctx, "Cascade: cast Living End without paying its mana cost?", "Living End")).Should().BeFalse();
    }
}
