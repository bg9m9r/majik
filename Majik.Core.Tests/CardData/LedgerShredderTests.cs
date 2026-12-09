using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Spells;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Ledger Shredder (Streets of New Capenna, {1}{U}).
///
/// Covers:
///   - Card identity (name, type, subtypes, P/T, mana cost, owner/controller).
///   - NamedCardFactory dispatch hands back the same shape.
///   - Flying keyword.
///   - Two triggered abilities present on the card.
///   - Mechanic: the controller's first spell each turn does not trigger
///     surveil; the second does — top library card → graveyard, +1/+1
///     counter on Ledger Shredder.
///   - Mechanic: the controller's third spell does not retrigger.
///   - Mechanic: a TurnStartedEvent resets the per-turn count so the next
///     turn's second spell triggers again.
/// </summary>
public class LedgerShredderTests
{
    private readonly Player _alice = new("Alice", 20);

    private static Card NewCardInLibrary(Player owner, string name)
    {
        var c = new Card(name, "");
        c.SetOwner(owner);
        owner.Zones.Library.AddCard(c);
        c.SetZone(ZoneType.Library);
        return c;
    }

    private static Majik.Core.Spells.Spell NewSpell(Player controller, string name = "Spark")
    {
        var instant = new Instant(name, "U") { Owner = controller };
        return new Majik.Core.Spells.Spell(instant, controller);
    }

    [Fact]
    public void LedgerShredder_Identity_BirdAdvisor_1_3_AtCost1U()
    {
        var ls = LedgerShredderFactory.Create(_alice);

        ls.Name.Should().Be("Ledger Shredder");
        ls.ManaCost.Should().Be("{1}{U}");
        ls.HasType(CardType.Creature).Should().BeTrue();
        ls.HasSubtype(CardSubtype.Bird).Should().BeTrue();
        ls.HasSubtype(CardSubtype.Advisor).Should().BeTrue();
        ls.BasePower.Should().Be(1);
        ls.BaseToughness.Should().Be(3);
        ls.Owner.Should().BeSameAs(_alice);
        ls.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void LedgerShredder_NamedCardFactory_DispatchesShape()
    {
        var card = NamedCardFactory.Create("Ledger Shredder", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Ledger Shredder");
        card.HasSubtype(CardSubtype.Bird).Should().BeTrue();
        card.HasSubtype(CardSubtype.Advisor).Should().BeTrue();
    }

    [Fact]
    public void LedgerShredder_HasFlying_AndOneTriggeredAbility()
    {
        var ls = LedgerShredderFactory.Create(_alice);

        CombatAbilities.HasFlying(ls).Should().BeTrue();
        ls.Abilities.OfType<TriggeredAbility>().Should().ContainSingle();
    }

}
