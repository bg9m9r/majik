using FluentAssertions;
using Majik.Bot.Search;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #3981 — the bot does not propose an activation whose resolution would
/// change nothing now (<see cref="ActivatedAbility.WouldChangeSomething"/>):
/// the full-game gate's no-change rule, applied before choosing. Before, it
/// tapped Ugin's Labyrinth to return nothing 607 times in one gate and
/// connived 0 with Spymaster's Vault.
/// </summary>
public class IdleActivationTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static Permanent Put(BotTestScenario s, Player p, string name,
        Majik.Core.Zones.ZoneType zone = Majik.Core.Zones.ZoneType.Battlefield)
    {
        var zones = new Majik.Core.Services.ZoneService(s.Bus);
        var card = DeckCardBuilder.Build(name, p, Repo, new Majik.Core.Effects.ReplacementBus(),
            new Majik.Core.Effects.ContinuousEffectsService(), triggers: null, zones, s.Bus,
            routeThroughNamedFactories: true);
        p.Zones.Library.AddCard(card);
        zones.MoveCardTo(card, zone, p);
        return (Permanent)card;
    }

    private static IEnumerable<IActivatedAbility> Activations(GameContext ctx, Player self, ICard source) =>
        LegalActionEnumerator.ForPriority(ctx, self)
            .OfType<PriorityAction.ActivateAbility>()
            .Where(a => ReferenceEquals(a.Ability.Source, source))
            .Select(a => a.Ability);

    [Fact]
    public void UginsLabyrinth_WithNothingExiled_IsNotProposed_AndWithACardExiled_Is()
    {
        var s = new BotTestScenario();
        var labyrinth = Put(s, s.Self, "Ugin's Labyrinth");

        Activations(s.Context, s.Self, labyrinth).Should().BeEmpty("there is no exiled card to return");

        // CR 607.2a — a card is exiled with the land only while it is in exile.
        labyrinth.AddImprinted(Put(s, s.Self, "Kozilek, Butcher of Truth", Majik.Core.Zones.ZoneType.Exile));
        Activations(s.Context, s.Self, labyrinth).Should().ContainSingle("the exiled card would return to hand");
    }

    [Fact]
    public void SpymastersVault_ConnivesOnlyWhenACreatureDiedThisTurn()
    {
        var s = new BotTestScenario();
        var vault = Put(s, s.Self, "Spymaster's Vault");
        Put(s, s.Self, "Swamp");
        s.AddCreatureToBattlefield(s.Self, "Grizzly Bears", 2, 2);
        var turn = new TurnState();
        var ctx = new GameContext(s.Self, new[] { s.Self, s.Opponent }, s.Self, 1, StepStateType.PreCombatMain, s.Stack,
            landPlayAvailable: false, turnState: turn);

        Activations(ctx, s.Self, vault).Should().BeEmpty("X = 0: conniving 0 changes nothing");

        turn.RecordCreatureDied(s.Opponent);
        Activations(ctx, s.Self, vault).Should().ContainSingle("X = 1");
    }
    [Theory]
    [InlineData("Basking Broodscale", "Forest")]
    [InlineData("Emperor of Bones", "Swamp")]
    public void Adapt_IsProposedOnce_ThenNotWhileTheCreatureHasCounters(string creature, string land)
    {
        var s = new BotTestScenario();
        var adapter = Put(s, s.Self, creature);
        Put(s, s.Self, land);
        Put(s, s.Self, land);
        Put(s, s.Self, land);

        Activations(s.Context, s.Self, adapter).Should().ContainSingle(a => ReferenceEquals(a.Source, adapter), "no counters yet (CR 701.46a)");

        adapter.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);
        Activations(s.Context, s.Self, adapter).Should().BeEmpty("it already has a +1/+1 counter: Adapt would do nothing");
    }

    [Fact]
    public void AdaptGrantedByAgathasSoulCauldron_IsJudgedByTheBearersCounters()
    {
        // The cauldron re-homes Adapt onto a creature that has +1/+1 counters by
        // definition (Dryad Arbor, Delighted Halfling, Young Wolf, Badgermole Cub
        // in the Yawgmoth deck): it can never change anything, and the bot must
        // not tap mana for it. Judged by the bearer, not the exiled card.
        var s = new BotTestScenario();
        var exiled = Put(s, s.Self, "Basking Broodscale");
        var bearer = Put(s, s.Self, "Dryad Arbor");
        Put(s, s.Self, "Forest");
        Put(s, s.Self, "Forest");
        var adapt = exiled.Abilities.OfType<ActivatedAbility>().Single(a => a.Effects.Any(e => e is Effect { Description: var d } && d.StartsWith("Adapt")));
        var granted = adapt.RebindTo(bearer, s.Self);

        granted.WouldChangeAnythingNow(s.Context).Should().BeTrue("the bearer has no counter yet");
        bearer.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);
        granted.WouldChangeAnythingNow(s.Context).Should().BeFalse("the bearer has a counter, so Adapt changes nothing");
        adapt.WouldChangeAnythingNow(s.Context).Should().BeTrue("the exiled card's own counters are not the bearer's");
    }

    private static IEnumerable<LoyaltyAbility> LoyaltyOffers(GameContext ctx, Player self, ICard source) =>
        LegalActionEnumerator.ForPriority(ctx, self)
            .OfType<PriorityAction.ActivateLoyaltyAbility>()
            .Where(a => ReferenceEquals(a.Ability.Source, source))
            .Select(a => a.Ability);

    private static Creature Add(BotTestScenario s, Player p, string name, string cost, int pw, int t, bool token = false)
    {
        var c = new Creature(name, cost, pw, t);
        c.ChangeOwner(p);
        c.ChangeController(p);
        p.Zones.Battlefield.AddCard(c);
        if (token) c.MarkAsToken();
        return c;
    }

    [Fact]
    public void GristMinusTwo_IsProposedOnlyWhenTheBotWouldTakeTheSacrifice()
    {
        // #3898 — "You may sacrifice a creature. When you do, destroy target ...":
        // declining leaves only the -2 cost (loyalty down, nothing else), so the
        // bot does not activate it unless it would take the trade.
        var s = new BotTestScenario();
        var grist = Put(s, s.Self, "Grist, the Hunger Tide");
        const int minus2 = -2;
        bool Offered() => LoyaltyOffers(s.Context, s.Self, grist).Any(a => a.LoyaltyChange == minus2);

        Offered().Should().BeFalse("no creature to sacrifice, nothing to destroy");

        var yawgmoth = Add(s, s.Self, "Yawgmoth, Thran Physician", "{2}{B}{B}", 2, 4);
        Offered().Should().BeFalse("only a key creature to give up and no opposing target");

        var memnite = Add(s, s.Opponent, "Memnite", "{0}", 1, 1);
        Offered().Should().BeFalse("Yawgmoth is worth more than a Memnite");

        var goyf = Add(s, s.Opponent, "Tarmogoyf", "{1}{G}", 4, 5);
        Offered().Should().BeFalse("Yawgmoth is worth more than a Tarmogoyf");
        Add(s, s.Self, "Insect", "", 1, 1, token: true);
        Offered().Should().BeTrue("a token for a Tarmogoyf is a good trade");
        LoyaltyOffers(s.Context, s.Self, grist).Should().Contain(a => a.LoyaltyChange == 1, "+1 raises loyalty: always a change");
        _ = memnite; _ = goyf; _ = yawgmoth;
    }
}
