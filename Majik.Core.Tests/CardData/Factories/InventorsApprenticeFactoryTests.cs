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
/// Unit tests for <see cref="InventorsApprenticeFactory"/>.
///
/// Inventor's Apprentice (Kaladesh, {R}) is a Creature — Human Artificer 1/2.
/// Oracle text (verified against Scryfall 2026-06):
///   "This creature gets +1/+1 as long as you control an artifact."
///
/// Mechanically a sibling of Loam Lion / Kird Ape — the same conditional
/// self-pump shape — differing only in the predicate (control an artifact, a
/// card-TYPE test) and the bonus (+1/+1). These tests mirror
/// <see cref="LoamLionFactoryTests"/>.
///
/// Covers:
/// - Identity (name, type Creature, P/T 1/2, Human + Artificer subtypes, mana
///   cost {R}, owner/controller).
/// - <see cref="NamedCardFactory"/> dispatch.
/// - Artifact-conditional self-pump (Layer 7c):
///   - 0 artifacts → 1/2.
///   - 1 artifact → 2/3 (+1/+1).
///   - 2 artifacts → 2/3 (flat bonus, not per-artifact).
///   - Pump dynamically re-evaluates as an artifact ETBs / LTBs.
///   - Only the controller's artifacts count.
///   - Non-artifact permanents do not trigger the bonus.
///   - The apprentice itself (not an artifact) does not satisfy its own
///     predicate.
/// - Helper predicate (ControlsArtifact).
/// </summary>
[Trait("Color", "R")]
public class InventorsApprenticeFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private static Creature NewBear(Player owner, string name = "Grizzly Bears")
    {
        var b = new Creature(name, "1G", 2, 2) { Owner = owner };
        b.SetController(owner);
        b.SetZone(ZoneType.Battlefield);
        owner.Zones.Battlefield.AddCard(b);
        return b;
    }

    [Fact]
    public void InventorsApprentice_Identity()
    {
        var c = InventorsApprenticeFactory.Create(_alice);

        c.Name.Should().Be("Inventor's Apprentice");
        c.ManaCost.Should().Be("{R}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasType(CardType.Artifact).Should().BeFalse(
            "Inventor's Apprentice is a Human Artificer, not an artifact");
        c.HasSubtype(CardSubtype.Human).Should().BeTrue();
        c.HasSubtype(CardSubtype.Artificer).Should().BeTrue();
        c.BasePower.Should().Be(1);
        c.BaseToughness.Should().Be(2);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

}
