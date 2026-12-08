using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="WildNacatlFactory"/>.
///
/// Wild Nacatl ({G}, Creature — Cat Warrior 1/1). Oracle text:
///   "This creature gets +1/+1 as long as you control a Mountain.
///    This creature gets +1/+1 as long as you control a Plains."
///
/// Covers:
/// - Identity (name, type Creature, P/T 1/1, Cat + Warrior subtypes,
///   mana cost {G}, owner/controller).
/// - <see cref="NamedCardFactory"/> dispatch.
/// - Two independent Layer 7c conditional self-pumps (CR 613.7c):
///   - No Mountain, no Plains -> 1/1.
///   - Mountain only -> 2/2.
///   - Plains only -> 2/2.
///   - Mountain + Plains -> 3/3.
///   - Two Mountains -> 2/2 (each clause is a flat +1/+1, not per-land).
///   - Dynamic re-evaluation as lands ETB / LTB.
///   - Only the controller's lands count.
/// </summary>
[Trait("Color", "G")]
public class WildNacatlFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private static Land NewBasic(Player owner, CardSubtype landType, string name)
    {
        var land = new Land(name, subtypes: new[] { landType });
        land.SetOwner(owner);
        land.SetController(owner);
        land.SetZone(ZoneType.Battlefield);
        owner.Zones.Battlefield.AddCard(land);
        return land;
    }

    [Fact]
    public void WildNacatl_Identity()
    {
        var n = WildNacatlFactory.Create(_alice);

        n.Name.Should().Be("Wild Nacatl");
        n.ManaCost.Should().Be("{G}");
        n.HasType(CardType.Creature).Should().BeTrue();
        n.HasSubtype(CardSubtype.Cat).Should().BeTrue();
        n.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        n.BasePower.Should().Be(1);
        n.BaseToughness.Should().Be(1);
        n.Owner.Should().BeSameAs(_alice);
        n.Controller.Should().BeSameAs(_alice);
    }
    private (Creature nacatl, ContinuousEffectsService effects) NewNacatlOnBattlefield()
    {
        var effects = new ContinuousEffectsService();
        var bus = new EventBus();
        var zones = new ZoneService(bus);
        var nacatl = WildNacatlFactory.Create(_alice, effects, bus);
        zones.MoveCard(nacatl, ZoneType.Library, ZoneType.Battlefield, _alice);
        nacatl.ActiveEffects = effects;
        return (nacatl, effects);
    }

    [Fact]
    public void NoLands_StaysOneOne()
    {
        var (n, _) = NewNacatlOnBattlefield();
        n.Power.Should().Be(1);
        n.Toughness.Should().Be(1);
    }

    [Fact]
    public void MountainOnly_PumpsTwoTwo()
    {
        var (n, _) = NewNacatlOnBattlefield();
        NewBasic(_alice, CardSubtype.Mountain, "Mountain");

        n.Power.Should().Be(2, "1 + 1 for controlling a Mountain");
        n.Toughness.Should().Be(2);
    }

    [Fact]
    public void PlainsOnly_PumpsTwoTwo()
    {
        var (n, _) = NewNacatlOnBattlefield();
        NewBasic(_alice, CardSubtype.Plains, "Plains");

        n.Power.Should().Be(2, "1 + 1 for controlling a Plains");
        n.Toughness.Should().Be(2);
    }

    [Fact]
    public void MountainAndPlains_PumpsThreeThree()
    {
        var (n, _) = NewNacatlOnBattlefield();
        NewBasic(_alice, CardSubtype.Mountain, "Mountain");
        NewBasic(_alice, CardSubtype.Plains, "Plains");

        n.Power.Should().Be(3, "1 + 1 Mountain + 1 Plains");
        n.Toughness.Should().Be(3);
    }

    [Fact]
    public void TwoMountains_OnlyOneBonus_TwoTwo()
    {
        var (n, _) = NewNacatlOnBattlefield();
        NewBasic(_alice, CardSubtype.Mountain, "Mountain1");
        NewBasic(_alice, CardSubtype.Mountain, "Mountain2");

        n.Power.Should().Be(2, "the Mountain clause is a flat +1/+1, not per-Mountain");
        n.Toughness.Should().Be(2);
    }

    [Fact]
    public void DynamicallyReevaluates_OnLandComingAndGoing()
    {
        var (n, effects) = NewNacatlOnBattlefield();

        n.Power.Should().Be(1);

        // Bystander lands here are added/removed via raw zone ops with no
        // ActiveEffects wired, so they don't bump the layer-system generation.
        // In production a land ETB/LTB rides a CardMovedEvent that invalidates
        // the cache; invalidate explicitly via Clear() at each such point.
        var mountain = NewBasic(_alice, CardSubtype.Mountain, "Mountain");
        effects.Clear();
        n.Power.Should().Be(2);

        var plains = NewBasic(_alice, CardSubtype.Plains, "Plains");
        effects.Clear();
        n.Power.Should().Be(3);
        n.Toughness.Should().Be(3);

        _alice.Zones.Battlefield.RemoveCard(mountain);
        mountain.SetZone(ZoneType.Graveyard);
        effects.Clear();
        n.Power.Should().Be(2, "Mountain gone -> only the Plains clause remains");

        _alice.Zones.Battlefield.RemoveCard(plains);
        plains.SetZone(ZoneType.Graveyard);
        effects.Clear();
        n.Power.Should().Be(1);
        n.Toughness.Should().Be(1);
    }

    [Fact]
    public void OpponentsLandsDoNotCount()
    {
        var (n, _) = NewNacatlOnBattlefield();
        NewBasic(_bob, CardSubtype.Mountain, "Mountain");
        NewBasic(_bob, CardSubtype.Plains, "Plains");

        n.Power.Should().Be(1,
            "the clauses read 'YOU control', not the opponent's lands");
        n.Toughness.Should().Be(1);
    }

    [Fact]
    public void HelperPredicates()
    {
        WildNacatlFactory.ControlsLandSubtype(_alice, CardSubtype.Mountain, effects: null)
            .Should().BeFalse();
        WildNacatlFactory.ControlsLandSubtype(_alice, CardSubtype.Plains, effects: null)
            .Should().BeFalse();

        NewBasic(_alice, CardSubtype.Mountain, "Mountain");
        WildNacatlFactory.ControlsLandSubtype(_alice, CardSubtype.Mountain, effects: null)
            .Should().BeTrue();
        WildNacatlFactory.ControlsLandSubtype(_alice, CardSubtype.Plains, effects: null)
            .Should().BeFalse();
    }

    [Fact]
    public void TwoWildNacatls_EachCountTheLands_WithoutReadingEachOther()
    {
        // CR 613 — each pump asks whether its controller controls a Mountain.
        // Read through the other Nacatl's full characteristics, the two layer
        // passes would enter each other (a contained fault in the full-game gate).
        using var game = new Majik.TestSupport.TestGame();
        var faults = new System.Collections.Concurrent.ConcurrentBag<string>();
        void OnFault(Exception ex, string context)
        {
            if (context.StartsWith("Wild Nacatl", StringComparison.Ordinal)) faults.Add(ex.Message);
        }
        Majik.Core.Game.EngineDiagnostics.Reported += OnFault;
        try
        {
            var first = (Permanent)game.Place(game.Alice, "Wild Nacatl");
            var second = (Permanent)game.Place(game.Alice, "Wild Nacatl");
            game.Place(game.Alice, "Mountain");

            var a = (Majik.Core.Effects.CreatureCharacteristics)game.Services.Effects.Compute(first);
            var b = (Majik.Core.Effects.CreatureCharacteristics)game.Services.Effects.Compute(second);

            (a.Power, a.Toughness).Should().Be((2, 2), "a Mountain: +1/+1");
            (b.Power, b.Toughness).Should().Be((2, 2), "a Mountain: +1/+1");
            faults.Should().BeEmpty("neither layer pass re-enters the other");
        }
        finally { Majik.Core.Game.EngineDiagnostics.Reported -= OnFault; }
    }
}
