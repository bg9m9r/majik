using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3919 — a loyalty ability's targets are chosen as it is activated (CR
/// 602.2b, 606.3), so the player is asked and the ability hits what they
/// chose. Each test aims at each of two candidates in turn, so an ability
/// that took the first candidate fails one of them.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Liliana, the Last Hope's +1: "Up to one target creature gets
    /// -2/-1 until your next turn."</summary>
    [Theory]
    [InlineData("Llanowar Elves", "Birds of Paradise")]
    [InlineData("Birds of Paradise", "Llanowar Elves")]
    public async Task LilianaTheLastHope_Plus1_ShrinksTheCreatureItTargets(string aimed, string spared)
    {
        var alice = new Seat { Hand = ["Liliana, the Last Hope"], Battlefield = ["Memnite"], Lands = Lands(CardSubtype.Swamp, 3) };
        var bob = new Seat { Battlefield = ["Llanowar Elves", "Birds of Paradise"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Liliana, the Last Hope", () => true),
            new Step(true, "Liliana, the Last Hope", () => true)
            { Activate = true, Loyalty = true, Ability = 0, From = ZoneType.Battlefield, Targets = [aimed] });

        ((Planeswalker)t.Find(t.Alice, "Liliana, the Last Hope", ZoneType.Battlefield)!).Loyalty.Should().Be(4, "CR 606.4 — +1 on the 3 she enters with");
        t.Find(t.Bob, aimed, ZoneType.Graveyard).Should().NotBeNull($"the {aimed} she targeted got -2/-1 and died (CR 704.5f)");
        t.Find(t.Bob, spared, ZoneType.Battlefield).Should().NotBeNull($"{spared} was not targeted");
    }

    /// <summary>Liliana's +1 is "up to one": with no target chosen it still
    /// resolves and she still gains loyalty (CR 115.1b, 606.4).</summary>
    [Fact]
    public async Task LilianaTheLastHope_Plus1_WithNoTarget_StillResolves()
    {
        var alice = new Seat { Hand = ["Liliana, the Last Hope"], Lands = Lands(CardSubtype.Swamp, 3) };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Liliana, the Last Hope", () => true),
            new Step(true, "Liliana, the Last Hope", () => true)
            { Activate = true, Loyalty = true, Ability = 0, From = ZoneType.Battlefield, Targets = ["none"] });

        ((Planeswalker)t.Find(t.Alice, "Liliana, the Last Hope", ZoneType.Battlefield)!).Loyalty.Should().Be(4);
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Battlefield).Should().NotBeNull("no creature was targeted");
    }

    /// <summary>Chandra, Torch of Defiance's −3: "Chandra deals 4 damage to
    /// target creature."</summary>
    [Theory]
    [InlineData("Llanowar Elves", "Birds of Paradise")]
    [InlineData("Birds of Paradise", "Llanowar Elves")]
    public async Task ChandraTorchOfDefiance_Minus3_DamagesTheCreatureItTargets(string aimed, string spared)
    {
        var alice = new Seat { Hand = ["Chandra, Torch of Defiance"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = new Seat { Battlefield = ["Llanowar Elves", "Birds of Paradise"] };
        var t = Build(alice, bob);
        var asked = new List<string>();
        t.Observe = p => { if (p.Label is { } l && l.Contains("4 damage")) lock (asked) asked.Add(l); };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Chandra, Torch of Defiance", () => true),
            new Step(true, "Chandra, Torch of Defiance", () => true)
            { Activate = true, Loyalty = true, Ability = 2, From = ZoneType.Battlefield, Targets = [aimed] });

        asked.Should().NotBeEmpty("the player is asked for the −3's target as it is activated (CR 602.2b)");
        ((Planeswalker)t.Find(t.Alice, "Chandra, Torch of Defiance", ZoneType.Battlefield)!).Loyalty.Should().Be(1);
        t.Find(t.Bob, aimed, ZoneType.Graveyard).Should().NotBeNull($"Chandra dealt 4 damage to the {aimed} she targeted");
        t.Find(t.Bob, spared, ZoneType.Battlefield).Should().NotBeNull($"{spared} was not targeted");
    }

    /// <summary>Karn Liberated's −3: "Exile target permanent." Aimed at
    /// Alice's own permanent it catches an ability that only offers the
    /// opponent's.</summary>
    [Theory]
    [InlineData("Llanowar Elves", true)]
    [InlineData("Memnite", false)]
    public async Task KarnLiberated_Minus3_ExilesThePermanentItTargets(string aimed, bool bobs)
    {
        var alice = new Seat { Battlefield = ["Karn Liberated", "Memnite"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Karn Liberated", () => true)
            { Activate = true, Loyalty = true, Ability = 1, From = ZoneType.Battlefield, Targets = [aimed] });

        var (owner, other, otherOwner) = bobs ? (t.Bob, "Memnite", t.Alice) : (t.Alice, "Llanowar Elves", t.Bob);
        t.Find(owner, aimed, ZoneType.Exile).Should().NotBeNull($"Karn exiled the {aimed} he targeted");
        t.Find(otherOwner, other, ZoneType.Battlefield).Should().NotBeNull($"{other} was not targeted");
    }

    /// <summary>Ugin, the Spirit Dragon's +2: "Ugin deals 3 damage to any
    /// target." Aimed at a player and at a creature.</summary>
    [Theory]
    [InlineData("Bob")]
    [InlineData("Llanowar Elves")]
    public async Task UginTheSpiritDragon_Plus2_DamagesTheTargetItNames(string aimed)
    {
        var alice = new Seat { Battlefield = ["Ugin, the Spirit Dragon"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Ugin, the Spirit Dragon", () => true)
            { Activate = true, Loyalty = true, Ability = 0, From = ZoneType.Battlefield, Targets = [aimed] });

        if (aimed == "Bob")
        {
            t.Bob.LifeTotal.Should().Be(17, "Ugin dealt 3 damage to Bob, the target");
            t.Find(t.Bob, "Llanowar Elves", ZoneType.Battlefield).Should().NotBeNull("the creature was not targeted");
        }
        else
        {
            t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("Ugin dealt 3 damage to the creature he targeted");
            t.Bob.LifeTotal.Should().Be(20, "Bob was not targeted");
        }
    }
}
