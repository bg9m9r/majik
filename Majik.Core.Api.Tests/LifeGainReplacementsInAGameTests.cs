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
    [Validates("Skullcrack", 1)]
    public async Task Skullcrack_StopsASpellsLifeGain_ThisTurnOnly()
    {
        var alice = new Seat { Hand = ["Skullcrack", "Sacred Nectar", "Sacred Nectar"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, .. Nectar] };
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
    [Validates("Skullcrack", 1)]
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
        var alice = new Seat { Hand = ["Sacred Nectar"], Battlefield = ["Roiling Vortex"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, .. Nectar], AutoPay = true };
        var bob = new Seat { Hand = ["Sacred Nectar"], Lands = Nectar };
        var t = Build(alice, bob);
        bool BobsTurn() => t.Facade.ActivePlayerId == t.Bob.Id;
        var steps = new List<Step>
        {
            new(true, "Sacred Nectar", () => !BobsTurn() && InMain(t)),
            new(false, "Sacred Nectar", () => t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PostCombatMain),
        };
        // In Bob's turn, before his second main phase, where he casts Nectar.
        if (activate) steps.Add(new Step(true, "Roiling Vortex", () => BobsTurn() && t.Facade.CurrentPhase != Majik.Core.StateMachine.StepStateType.PostCombatMain) { From = ZoneType.Battlefield, Activate = true });
        await Play(t, alice, bob, 2, 0, steps.ToArray());

        t.Bob.LifeTotal.Should().Be(20 - 1 + (activate ? 0 : 4), "1 damage in his upkeep; its controller's opponents can't gain life this turn");
        t.Alice.LifeTotal.Should().Be(20 - 1 + 4, "its controller still gains (after the 1 damage in her upkeep)");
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
