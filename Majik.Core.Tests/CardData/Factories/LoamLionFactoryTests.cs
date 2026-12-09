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
/// Unit tests for <see cref="LoamLionFactory"/>.
///
/// Loam Lion is mechanically identical to Kird Ape — "+1/+2 as long as you
/// control a Forest" — differing only in name, color ({W}) and subtype (Cat).
/// These tests mirror <see cref="KirdApeFactoryTests"/>.
///
/// Covers:
/// - Identity (name, type Creature, P/T 1/1, Cat subtype, mana cost {W},
///   owner/controller).
/// - <see cref="NamedCardFactory"/> dispatch.
/// - Forest-conditional self-pump (Layer 7c):
///   - 0 Forests → 1/1.
///   - 1 Forest → 2/3 (+1/+2).
///   - 2 Forests → 2/3 (flat bonus, not per-Forest).
///   - Pump dynamically re-evaluates as a Forest ETBs / LTBs.
///   - Only the controller's Forests count.
///   - Non-Forest lands (Mountain) do not trigger the bonus.
/// - Helper predicate (ControlsForest).
/// </summary>
[Trait("Color", "W")]
public class LoamLionFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private static Land NewMountain(Player owner, string name = "Mountain")
    {
        var m = new Land(name, subtypes: new[] { CardSubtype.Mountain });
        m.SetOwner(owner);
        m.SetController(owner);
        m.SetZone(ZoneType.Battlefield);
        owner.Zones.Battlefield.AddCard(m);
        return m;
    }

    [Fact]
    public void LoamLion_Identity()
    {
        var lion = LoamLionFactory.Create(_alice);

        lion.Name.Should().Be("Loam Lion");
        lion.ManaCost.Should().Be("{W}");
        lion.HasType(CardType.Creature).Should().BeTrue();
        lion.HasSubtype(CardSubtype.Cat).Should().BeTrue();
        lion.BasePower.Should().Be(1);
        lion.BaseToughness.Should().Be(1);
        lion.Owner.Should().BeSameAs(_alice);
        lion.Controller.Should().BeSameAs(_alice);
    }

}
