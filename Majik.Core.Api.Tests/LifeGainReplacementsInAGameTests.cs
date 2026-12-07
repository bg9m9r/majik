using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3887 — "can't gain life" and the other replacements of a player's life
/// gain and counters, in a real game (CR 119.6, 614.1, 122.1). Each player's
/// life gain and counters go through the game's replacement bus: a static
/// ability applies only while its permanent is on the battlefield (CR
/// 611.3a), a "this turn" effect ends with the turn (CR 514.2), and each
/// kind of gain is stopped: a spell's, lifelink's and a trigger's.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static readonly CardSubtype[] Nectar = [CardSubtype.Plains, CardSubtype.Plains];
    private static bool InMain(Table t) => t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PreCombatMain;

    // ---------------------------------------------------------------- Skullcrack

    [Fact]
    public async Task Skullcrack_StopsASpellsLifeGain_ThisTurnOnly()
    {
        var alice = new Seat { Hand = ["Skullcrack", "Sacred Nectar", "Sacred Nectar"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, .. Nectar], AutoPay = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 3, 0,
            new Step(true, "Skullcrack", () => t.Facade.CurrentTurn == 1) { Targets = ["Bob"] },
            new Step(true, "Sacred Nectar", () => t.Facade.CurrentTurn == 1 && t.Cast.Contains("Skullcrack") && t.Facade.LiveStack.Count == 0),
            new Step(true, "Sacred Nectar", () => t.Facade.CurrentTurn == 3));

        t.Bob.LifeTotal.Should().Be(17);
        t.Alice.LifeTotal.Should().Be(24, "Sacred Nectar's 4 life is not gained on turn 1 (no player can, CR 119.6); the second is gained on turn 3");
    }

    [Fact]
    public async Task Skullcrack_StopsLifelink_AndATriggersLifeGain()
    {
        // Kor Firewalker: "Whenever a player casts a red spell, you may gain 1 life."
        var alice = new Seat
        {
            Hand = ["Skullcrack", "Lightning Bolt"], Battlefield = ["Vampire Nighthawk", "Kor Firewalker"],
            Lands = Lands(CardSubtype.Mountain, 3), Attackers = ["Vampire Nighthawk"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Skullcrack", () => InMain(t)) { Targets = ["Bob"] },
            new Step(true, "Lightning Bolt", () => InMain(t) && t.Cast.Contains("Skullcrack") && t.Facade.LiveStack.Count == 0) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(20 - 3 - 3 - 2, "Skullcrack, Bolt and the Nighthawk");
        t.Alice.LifeTotal.Should().Be(21,
            "Skullcrack's cast trigger gains 1 before Skullcrack resolves; Bolt's cast trigger and the Nighthawk's lifelink gain nothing");
    }

    // ---------------------------------------------------------------- statics on the battlefield

    [Theory]
    [InlineData("Rampaging Ferocidon", 0)]
    [InlineData("Sunspine Lynx", 0)]
    public async Task PlayersCantGainLife_WhileItsOnTheBattlefield(string card, int upkeepDamage)
    {
        var alice = new Seat { Hand = ["Sacred Nectar"], Lands = Nectar };
        var bob = new Seat { Battlefield = [card] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Sacred Nectar", () => true));

        t.Alice.LifeTotal.Should().Be(20 - upkeepDamage, $"{card}: players can't gain life");
    }

    [Theory]
    [InlineData("Rampaging Ferocidon")]
    [InlineData("Sunspine Lynx")]
    [InlineData("Roiling Vortex")]
    public async Task PlayersCanGainLife_WhileItIsInALibrary(string card)
    {
        var alice = new Seat { Hand = ["Sacred Nectar"], Lands = Nectar };
        var bob = new Seat { Library = [card] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Sacred Nectar", () => true));

        t.Alice.LifeTotal.Should().Be(24, "a static ability works only on the battlefield (CR 611.3a)");
    }

    [Fact]
    public async Task RampagingFerocidon_Destroyed_LifeGainResumes()
    {
        var alice = new Seat { Hand = ["Lightning Bolt", "Sacred Nectar"], Lands = [CardSubtype.Mountain, .. Nectar] };
        var bob = new Seat { Battlefield = ["Rampaging Ferocidon"] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Lightning Bolt", () => InMain(t)) { Targets = ["Rampaging Ferocidon"] },
            new Step(true, "Sacred Nectar", () => t.Find(t.Bob, "Rampaging Ferocidon", ZoneType.Graveyard) is not null && t.Facade.LiveStack.Count == 0));

        t.Alice.LifeTotal.Should().Be(24, "she gains once it has left the battlefield");
    }

    // ---------------------------------------------------------------- Roiling Vortex

    [Theory]
    [Validates("Roiling Vortex", 3)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoilingVortex_R_OpponentsCantGainLifeThisTurn_ItsControllerCan(bool activate)
    {
        // Each Soul Warden gains its controller 1 life whenever another creature enters.
        var alice = new Seat
        {
            Hand = ["Grizzly Bears"], Battlefield = ["Roiling Vortex", "Soul Warden"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Forest], AutoPay = true,
        };
        var bob = new Seat { Hand = ["Grizzly Bears"], Battlefield = ["Soul Warden"], Lands = [CardSubtype.Forest, CardSubtype.Forest] };
        var t = Build(alice, bob);
        var gains = new List<(string Who, int Turn, int Amount)>();
        // Life gained, read between prompts (each gain resolves before the next priority).
        var last = new Dictionary<string, int> { ["Alice"] = 20, ["Bob"] = 20 };
        t.Observe = _ =>
        {
            lock (gains)
                foreach (var p in new[] { t.Alice, t.Bob })
                {
                    if (p.LifeTotal > last[p.Name]) gains.Add((p.Name, t.Facade.CurrentTurn, p.LifeTotal - last[p.Name]));
                    last[p.Name] = p.LifeTotal;
                }
        };
        bool BobsTurn() => t.Facade.ActivePlayerId == t.Bob.Id;
        bool Activated() => t.Facade.Replacements.Registered<Majik.Core.Effects.LifeGainIntent>().OfType<Majik.Core.Effects.CantGainLife>().Any();
        var steps = new List<Step>
        {
            new(true, "Grizzly Bears", () => !BobsTurn() && InMain(t) && t.Facade.LiveStack.Count == 0 && (!activate || Activated())),
            new(false, "Grizzly Bears", () => BobsTurn() && InMain(t)),
        };
        if (activate) steps.Add(new Step(true, "Roiling Vortex", () => !BobsTurn() && InMain(t)) { From = ZoneType.Battlefield, Activate = true });
        await Play(t, alice, bob, 2, 0, steps.ToArray());

        int Gained(string who, int turn) => gains.Where(g => g.Who == who && g.Turn == turn).Sum(g => g.Amount);
        const int first = 1; // Alice's turn; Bob's is the next
        Gained("Alice", first).Should().Be(1, "its controller still gains this turn");
        Gained("Bob", first).Should().Be(activate ? 0 : 1, "its controller's opponents can't gain life this turn");
        Gained("Alice", first + 1).Should().Be(1);
        Gained("Bob", first + 1).Should().Be(1, "the effect ends with the turn");
    }

    /// <summary>The bot resolves abilities in simulated copies of the game,
    /// which share the cards' abilities: {R} resolving in a copy registers on
    /// the copy's bus, never the live game's.</summary>
    [Fact]
    public async Task RoilingVortex_R_ResolvedInASimulatedGame_LeavesTheLiveGameUnchanged()
    {
        var t = Build(new Seat { Battlefield = ["Roiling Vortex"] }, new Seat());
        int Registered(Majik.Core.Effects.ReplacementBus? bus) =>
            bus?.Registered<Majik.Core.Effects.LifeGainIntent>().Count() ?? 0;
        var live = Registered(t.Facade.Replacements);

        var sandbox = Majik.Core.Simulation.SandboxGame.From(
            new[] { t.Alice, t.Bob }, new Majik.Core.Random.GameRandom(1), _ => null!);
        var players = sandbox.State.Players;
        var alice = players.Single(p => p.Id == t.Alice.Id);
        var vortex = alice.Zones.Battlefield.GetCards().Single(c => c.Name == "Roiling Vortex");
        var ability = vortex.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single();
        var game = new Majik.Core.Game.GameContext(alice, players, alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, new Majik.Core.Stack.Stack(new Majik.Core.Events.EventBus()));
        await ability.ResolveAsync(null, game);

        Registered(t.Facade.Replacements).Should().Be(live, "a simulated activation leaves the live game alone");
        Registered(alice.Replacements).Should().Be(1, "it registered on the simulated game's bus");
    }

    /// <summary>A simulated copy of the game sees the battlefield's "players
    /// can't gain life" statics through its own bus, so the bot's search plays
    /// the same rules as the game.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASimulatedGame_SeesTheBattlefieldsCantGainLife(bool ferocidon)
    {
        var t = Build(new Seat { Battlefield = ferocidon ? ["Rampaging Ferocidon"] : [] }, new Seat());
        var sandbox = Majik.Core.Simulation.SandboxGame.From(
            new[] { t.Alice, t.Bob }, new Majik.Core.Random.GameRandom(1), _ => null!);
        var bob = sandbox.State.Players.Single(p => p.Id == t.Bob.Id);

        bob.GainLife(3);

        bob.LifeTotal.Should().Be(ferocidon ? 20 : 23);
        t.Bob.LifeTotal.Should().Be(20, "the live game is untouched");
    }

    // ---------------------------------------------------------------- Boon Reflection

    [Theory]
    [InlineData(true, 28)]
    [InlineData(false, 24)]
    public async Task BoonReflection_DoublesItsControllersLifeGain_WhileOnTheBattlefield(bool onBattlefield, int life)
    {
        var alice = new Seat
        {
            Hand = ["Sacred Nectar"], Battlefield = onBattlefield ? ["Boon Reflection"] : [],
            Library = onBattlefield ? [] : ["Boon Reflection"], Lands = Nectar,
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Sacred Nectar", () => true));

        t.Alice.LifeTotal.Should().Be(life);
    }

    // ---------------------------------------------------------------- player counters

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Solemnity_PlayersCantGetCounters(bool solemnity, int poison)
    {
        var alice = new Seat { Battlefield = ["Glistener Elf"], Attackers = ["Glistener Elf"] };
        var bob = new Seat { Battlefield = solemnity ? ["Solemnity"] : [] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0);

        t.Bob.PoisonCounters.Should().Be(poison);
        t.Bob.LifeTotal.Should().Be(20, "infect damage to a player is poison counters");
    }
}
