using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3720 — every card draw publishes a <see cref="CardDrawnEvent"/> (CR 121.1,
/// 121.2), in a real game through <see cref="GameFacade"/> with deck-built cards
/// and two remote seats: the draw step and a spell's draw both reach the
/// "whenever a player draws a card" triggers, miracle (CR 702.94) and the
/// per-turn draw tally. #3695 — the Army Orcish Bowmasters amasses survives.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Each player's life at the start of each of their precombat
    /// main phases, by turn number.</summary>
    private static Dictionary<int, (int Alice, int Bob)> LifeAtMain(Table t)
    {
        var life = new Dictionary<int, (int, int)>();
        var turn = 0;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => turn = e.TurnNumber);
        t.Facade.EventBus.Subscribe<StepStartedEvent>(e =>
        {
            if (e.StepType == StepStateType.PreCombatMain) lock (life) life[turn] = (t.Alice.LifeTotal, t.Bob.LifeTotal);
        });
        return life;
    }

    [Fact]
    public async Task OrcishBowmasters_DealsOneDamage_WhenTheOpponentDrawsASecondCard_NotForTheirDrawStepCard()
    {
        var alice = new Seat { Battlefield = ["Orcish Bowmasters"] };
        var bob = new Seat { Hand = ["Divination"], Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island] };
        var t = Build(alice, bob);
        var life = LifeAtMain(t);
        var turn = 0;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => turn = e.TurnNumber);
        var draws = new List<string>();
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e => { lock (draws) draws.Add(e.Player.Name); });

        await Play(t, alice, bob, 2, 0,
            new Step(false, "Divination", () => turn == 2 && life.ContainsKey(2)));

        draws.Should().Equal(new[] { "Bob", "Bob", "Bob" }, "Bob draws in his draw step, then two for Divination (CR 121.2)");
        life[2].Bob.Should().Be(20, "the first card Bob draws in his draw step does not trigger Orcish Bowmasters");
        t.Bob.LifeTotal.Should().Be(18, "each of Divination's two draws makes Bowmasters deal 1 damage");
    }

    [Fact]
    public async Task OrcishBowmasters_FlashedInAfterTheDrawStepCard_TriggersOnEachLaterDraw()
    {
        var alice = new Seat { Hand = ["Orcish Bowmasters"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat { Hand = ["Divination"], Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island] };
        var t = Build(alice, bob);
        var turn = 0;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => turn = e.TurnNumber);
        var bobDraws = 0;
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e => { if (ReferenceEquals(e.Player, t.Bob)) Interlocked.Increment(ref bobDraws); });
        var bowmasters = t.Find(t.Alice, "Orcish Bowmasters", ZoneType.Hand)!;

        await Play(t, alice, bob, 2, 0,
            // A land on turn 1 keeps Alice at seven cards, so she keeps Bowmasters through cleanup.
            new Step(true, "Wastes", () => turn == 1) { PlayLand = true },
            new Step(true, "Orcish Bowmasters", () => turn == 2 && bobDraws == 1),
            new Step(false, "Divination", () => turn == 2 && bowmasters.Zone == ZoneType.Battlefield));

        bobDraws.Should().Be(3);
        t.Bob.LifeTotal.Should().Be(17,
            "1 from Bowmasters entering, and 1 for each of Divination's draws: only the draw-step card, drawn before Bowmasters entered, is free (CR 504.1)");
        var army = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.Subtypes.Contains(CardSubtype.Army));
        (army.Power, army.Toughness).Should().Be((3, 3), "each of the three triggers amassed Orcs 1 onto the same Army (CR 701.49)");
    }

    [Fact]
    public async Task OrcishBowmasters_AmassedArmy_SurvivesAsAOneOne()
    {
        var alice = new Seat { Hand = ["Orcish Bowmasters"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Orcish Bowmasters", () => true));

        var army = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>()
            .Where(c => c.Subtypes.Contains(CardSubtype.Army)).ToList();
        army.Should().ContainSingle("CR 701.49b — amass creates a 0/0 Army and CR 701.49c puts the +1/+1 counter on it before state-based actions are checked");
        (army[0].Power, army[0].Toughness).Should().Be((1, 1));
    }

    [Fact]
    public async Task SheoldredTheApocalypse_SeesItsControllersDrawStepDraw()
    {
        var alice = new Seat { Hand = ["Sheoldred, the Apocalypse"], Lands = Lands(CardSubtype.Swamp, 4) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var life = LifeAtMain(t);
        var sheoldred = t.Find(t.Alice, "Sheoldred, the Apocalypse", ZoneType.Hand)!;

        await Play(t, alice, bob, 3, 0,
            new Step(true, "Sheoldred, the Apocalypse", () => true));

        sheoldred.Zone.Should().Be(ZoneType.Battlefield);
        life[3].Alice.Should().Be(life[2].Alice + 2,
            "Alice drew in her turn-3 draw step: Sheoldred's \"whenever you draw a card\" gains her 2 life");
    }

    [Fact]
    public async Task Miracle_IsOpenForTheFirstCardDrawnInATurn()
    {
        var alice = new Seat { LibraryTop = ["Reforge the Soul"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var open = MiracleOpenAtMain(t, 2);

        await Play(t, alice, bob, 2, 1);

        open().Should().BeTrue("CR 702.94a — the first card Alice drew this turn has miracle, so it may be cast for its miracle cost");
    }

    [Fact]
    public async Task Miracle_IsNotOpenForTheSecondCardDrawnInATurn()
    {
        var alice = new Seat { Hand = ["Divination"], LibraryTop = ["Lightning Bolt", "Reforge the Soul"], Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var turn = 0;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => turn = e.TurnNumber);
        var reforge = t.Find(t.Alice, "Reforge the Soul", ZoneType.Library) as Card;
        var drawnWithWindow = (bool?)null;
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e =>
        {
            if (ReferenceEquals(e.Card, reforge)) drawnWithWindow = reforge!.RuntimeMiracleCost != null;
        });

        await Play(t, alice, bob, 2, 1,
            new Step(true, "Divination", () => turn == 2 && t.Find(t.Alice, "Lightning Bolt", ZoneType.Hand) != null));

        drawnWithWindow.Should().BeFalse(
            "the draw-step card was Alice's first draw this turn (the tally counts it), so Divination's draw is not (CR 702.94a)");
    }

    /// <summary>Whether Alice's Reforge the Soul is in hand with its miracle
    /// window open at the start of her precombat main phase on turn
    /// <paramref name="onTurn"/>.</summary>
    private static Func<bool> MiracleOpenAtMain(Table t, int onTurn)
    {
        var turn = 0;
        var open = false;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => turn = e.TurnNumber);
        t.Facade.EventBus.Subscribe<StepStartedEvent>(e =>
        {
            if (turn != onTurn || e.StepType != StepStateType.PreCombatMain) return;
            open = t.Find(t.Alice, "Reforge the Soul", ZoneType.Hand) is Card { RuntimeMiracleCost: not null };
        });
        return () => open;
    }
}
