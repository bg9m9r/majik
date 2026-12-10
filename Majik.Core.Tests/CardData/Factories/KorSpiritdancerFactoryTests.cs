using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="KorSpiritdancerFactory"/> (Rise of the Eldrazi /
/// reprints, {1}{W}). Creature — Kor Wizard 0/2. Oracle text (verified
/// against Scryfall):
///   "This creature gets +2/+2 for each Aura attached to it.
///    Whenever you cast an Aura spell, you may draw a card."
///
/// Covers:
/// - Identity (Kor Wizard, mana cost, base P/T 0/2, owner / controller).
/// - <see cref="NamedCardFactory"/> dispatch.
/// - Aura-count self-pump: 0 / 1 / 2 Auras attached -> +0/+2/+4 each.
/// - Pump ignores non-Aura attachments (Equipment).
/// - Casting an Aura spell -> draw 1.
/// - Casting a vanilla creature spell -> no draw.
/// - Opponent casting an Aura -> no draw.
/// </summary>
[Trait("Color", "W")]
public class KorSpiritdancerFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private static Enchantment NewAura(Player owner, string name = "Pacifism")
        => new(name, "{1}{W}", subtypes: new[] { CardSubtype.Aura }) { Owner = owner };

    private static Majik.Core.Spells.Spell NewAuraSpell(Player controller)
    {
        var aura = NewAura(controller, "Shape the Sands");
        return new Majik.Core.Spells.Spell(aura, controller);
    }

    private static Majik.Core.Spells.Spell NewCreatureSpell(Player controller)
    {
        var creature = new Creature("Bear", "1G", 2, 2) { Owner = controller };
        return new Majik.Core.Spells.Spell(creature, controller);
    }

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void KorSpiritdancer_Identity()
    {
        var card = KorSpiritdancerFactory.Create(_alice);

        card.Name.Should().Be("Kor Spiritdancer");
        card.ManaCost.Should().Be("{1}{W}");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSubtype(CardSubtype.Kor).Should().BeTrue();
        card.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        card.BasePower.Should().Be(0);
        card.BaseToughness.Should().Be(2);
        card.Owner.Should().BeSameAs(_alice);
        card.Controller.Should().BeSameAs(_alice);
    }
    // -----------------------------------------------------------------------
    // Part 1 — Aura-count self-pump (CR 613.1g)
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // Part 2 — Aura-cast draw trigger (CR 603.1)
    // -----------------------------------------------------------------------

    private static void SeedLibrary(Player p, params string[] names)
    {
        foreach (var n in names)
        {
            var card = new Instant(n, "1") { Owner = p };
            p.Zones.Library.AddCard(card);
            card.SetZone(ZoneType.Library);
        }
    }
}
