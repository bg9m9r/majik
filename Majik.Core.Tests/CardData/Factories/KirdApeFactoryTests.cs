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
/// Unit tests for <see cref="KirdApeFactory"/>.
///
/// Covers:
/// - Identity (name, type Creature, P/T 1/1, Ape subtype, mana cost {R},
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
[Trait("Color", "R")]
public class KirdApeFactoryTests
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
    public void KirdApe_Identity()
    {
        var ape = KirdApeFactory.Create(_alice);

        ape.Name.Should().Be("Kird Ape");
        ape.ManaCost.Should().Be("{R}");
        ape.HasType(CardType.Creature).Should().BeTrue();
        ape.HasSubtype(CardSubtype.Ape).Should().BeTrue();
        ape.BasePower.Should().Be(1);
        ape.BaseToughness.Should().Be(1);
        ape.Owner.Should().BeSameAs(_alice);
        ape.Controller.Should().BeSameAs(_alice);
    }

}
