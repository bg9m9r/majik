using FluentAssertions;
using Moq;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #3907 — both bot agents (the client's <see cref="BotPlayerAgent"/> and the
/// engine's <see cref="HeuristicBotAgent"/>) answer a reflexive "you may"
/// (CR 603.12) and a choice of what to sacrifice (CR 701.21) through one
/// shared policy, <see cref="SacrificeTradePolicy"/>. Grist, the Hunger
/// Tide's −2 ("You may sacrifice a creature. When you do, destroy target
/// creature or planeswalker.") is resolved with each agent deciding:
/// <list type="bullet">
///   <item>with nothing of the opponent's to destroy, the bot says no and keeps
///   its creatures (the gate's regression: it sacrificed Yawgmoth, then the
///   now-mandatory trigger destroyed its own creature);</item>
///   <item>when it trades, it sacrifices its least valuable creature, never
///   Yawgmoth, and destroys the opponent's creature;</item>
///   <item>a trade that gives up more than it removes is declined.</item>
/// </list>
/// </summary>
public class ReflexiveTradePolicyTests
{
    public static TheoryData<string> Agents => new() { "client bot", "engine bot" };

    private static IPlayerAgent AgentFor(string which, Player self) => which == "client bot"
        ? new BotPlayerAgent(self, new BotConfig(ArchetypeName: "Midrange", Strategy: "heuristic"))
        : new HeuristicBotAgent();

    private static Permanent Put(Player p, Permanent card)
    {
        card.ChangeOwner(p);
        card.ChangeController(p);
        p.Game!.Place(p, card, ZoneType.Battlefield);
        return card;
    }

    private static Creature AddCreature(Player p, string name, string cost, int power, int toughness) =>
        (Creature)Put(p, new Creature(name, cost, power, toughness));

    /// <summary>Resolves Grist's −2 with <paramref name="agent"/> deciding, as
    /// the stack does, then the reflexive trigger that waits after it
    /// (CR 603.12). In the end step, so the priority round offers the bot no
    /// sorcery-speed action of its own.</summary>
    private static async Task ResolveMinusTwo(BotTestScenario s, Planeswalker grist, IPlayerAgent agent)
    {
        var minusTwo = grist.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2);
        var onStack = new ActivatedAbility(source: grist, controller: s.Self, costs: null, effects: minusTwo.Effects);
        s.Game.SetAgent(s.Self, agent);
        await onStack.ResolveAsync(agent, s.Context);
        s.Game.SetTurn(s.Self, StepStateType.End);
        await s.Game.ResolveAsync();
    }

    private static Planeswalker Grist(BotTestScenario s) => (Planeswalker)Put(s.Self, GristFactory.Create(s.Self));

    /// <summary>CR 702.11b / 603.3d — the policy counts only what the trigger
    /// could target (#4602): a hexproof creature of the opponent's is not it.</summary>
    [Theory]
    [MemberData(nameof(Agents))]
    public async Task OnlyAHexproofCreatureOfTheOpponents_TheBotDeclines(string which)
    {
        var s = new BotTestScenario();
        var grist = Grist(s);
        var wolf = AddCreature(s.Self, "Young Wolf", "{G}", 1, 1);
        var hexproof = new Creature("Hexproof Giant", "{4}{G}{G}", 6, 6);
        hexproof.AddAbility(new KeywordAbility("Hexproof", hexproof, s.Opponent));
        Put(s.Opponent, hexproof);

        await ResolveMinusTwo(s, grist, AgentFor(which, s.Self));

        s.Self.Zones.Battlefield.GetCards().Should().Contain(wolf,
            "the sacrifice would buy nothing: the trigger cannot target the opponent's creature");
        s.Opponent.Zones.Battlefield.GetCards().Should().Contain(hexproof);
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public async Task NothingOfTheOpponentsToDestroy_TheBotDeclines_AndKeepsItsCreatures(string which)
    {
        var s = new BotTestScenario();
        var grist = Grist(s);
        var yawgmoth = AddCreature(s.Self, "Yawgmoth, Thran Physician", "{2}{B}{B}", 2, 4);
        var wolf = AddCreature(s.Self, "Young Wolf", "{G}", 1, 1);
        var halfling = AddCreature(s.Self, "Delighted Halfling", "{G}", 1, 2);

        await ResolveMinusTwo(s, grist, AgentFor(which, s.Self));

        s.Self.Zones.Battlefield.GetCards().Should().Contain(new ICard[] { yawgmoth, wolf, halfling },
            "with no opposing creature or planeswalker the trigger could only destroy the bot's own: it says no");
        s.Self.Zones.Graveyard.GetCards().Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public async Task AGoodTrade_TheBotSacrificesItsLeastValuableCreature_AndDestroysTheOpponents(string which)
    {
        var s = new BotTestScenario();
        var grist = Grist(s);
        var yawgmoth = AddCreature(s.Self, "Yawgmoth, Thran Physician", "{2}{B}{B}", 2, 4);
        var insect = AddCreature(s.Self, "Insect", "", 1, 1);
        insect.MarkAsToken();
        var halfling = AddCreature(s.Self, "Delighted Halfling", "{G}", 1, 2);
        var goyf = AddCreature(s.Opponent, "Tarmogoyf", "{1}{G}", 4, 5);

        await ResolveMinusTwo(s, grist, AgentFor(which, s.Self));

        s.Self.Zones.Battlefield.GetCards().Should().NotContain(insect, "the token is the least valuable creature");
        s.Self.Zones.Battlefield.GetCards().Should().Contain(new ICard[] { yawgmoth, halfling }, "never a key creature");
        s.Opponent.Zones.Graveyard.GetCards().Should().Contain(goyf, "the trigger destroyed the opponent's creature");
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public async Task ABadTrade_OnlyAKeyCreatureForAOneDrop_TheBotDeclines(string which)
    {
        var s = new BotTestScenario();
        var grist = Grist(s);
        var yawgmoth = AddCreature(s.Self, "Yawgmoth, Thran Physician", "{2}{B}{B}", 2, 4);
        var memnite = AddCreature(s.Opponent, "Memnite", "{0}", 1, 1);

        await ResolveMinusTwo(s, grist, AgentFor(which, s.Self));

        s.Self.Zones.Battlefield.GetCards().Should().Contain(yawgmoth, "Yawgmoth is worth more than a Memnite");
        s.Opponent.Zones.Battlefield.GetCards().Should().Contain(memnite);
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public async Task ASacrificeChoice_CarriesTheSacrificeIntent_AndTheBotPicksTheLeastValuable(string which)
    {
        var s = new BotTestScenario();
        var yawgmoth = AddCreature(s.Self, "Yawgmoth, Thran Physician", "{2}{B}{B}", 2, 4);
        var wolf = AddCreature(s.Self, "Young Wolf", "{G}", 1, 1);
        ChoiceRequest? asked = null;
        var inner = AgentFor(which, s.Self);
        var agent = new Mock<IPlayerAgent>();
        agent.Setup(a => a.ChooseAsync(It.IsAny<GameContext>(), It.IsAny<ChoiceRequest>(), It.IsAny<CancellationToken>()))
            .Returns((GameContext ctx, ChoiceRequest req, CancellationToken ct) => { asked = req; return inner.ChooseAsync(ctx, req, ct); });
        var rc = new ResolutionContext(s.Self, agent.Object, s.Context, Array.Empty<IReadOnlyList<object>>());

        var chosen = await Majik.Core.Primitives.SacrificeChoice.ChooseAsync(rc, s.Self, p => p is Creature, "Choose a creature to sacrifice");

        asked!.Intent.Should().HaveFlag(BotIntent.Sacrifice).And.NotHaveFlag(BotIntent.Removal);
        chosen.Should().BeSameAs(wolf);
        yawgmoth.Zone.Should().Be(ZoneType.Battlefield);
    }
}
