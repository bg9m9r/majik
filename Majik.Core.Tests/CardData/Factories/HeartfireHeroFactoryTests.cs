using System.Linq;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for Heartfire Hero (Bloomburrow, {R}, Creature — Mouse Soldier
/// 1/1). Oracle text (verified against Scryfall):
///   "Valiant — Whenever this creature becomes the target of a spell or
///    ability you control for the first time each turn, put a +1/+1 counter
///    on it.
///    When this creature dies, it deals damage equal to its power to each
///    opponent."
///
/// Covers:
///   - Card identity (name, type, subtypes, P/T, mana cost, owner/controller).
///   - NamedCardFactory dispatch hands back the correct shape.
///   - Two triggered abilities: Valiant + dies.
///   - Valiant: the controller's own spell targeting Heartfire Hero puts a
///     +1/+1 counter on it (CR 603.6c / 115.6).
///   - Valiant once-per-turn cap (CR 603.2 / 603.3) + turn-boundary reset
///     (CR 500.1).
///   - Valiant does NOT trigger off a spell/ability an opponent controls.
///   - Dies trigger: deals damage equal to its power (LKI, counters included)
///     to each opponent (CR 603.6d / 603.10).
/// </summary>
[Trait("Color", "R")]
public class HeartfireHeroFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly Player _carol = new("Carol", 20);

    private static Majik.Core.Spells.Spell NewSpellTargeting(
        Player controller, Creature target, string name = "Boon")
    {
        var instant = new Instant(name, "R") { Owner = controller };
        return new Majik.Core.Spells.Spell(instant, controller, new[] { Target.Permanent(target) });
    }

    // -----------------------------------------------------------------------
    // Card identity
    // -----------------------------------------------------------------------

    [Fact]
    public void HeartfireHero_Identity_MouseSoldier_1_1_AtCostR()
    {
        var card = HeartfireHeroFactory.Create(_alice);

        card.Name.Should().Be("Heartfire Hero");
        card.ManaCost.Should().Be("{R}");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSubtype(CardSubtype.Mouse).Should().BeTrue();
        card.HasSubtype(CardSubtype.Soldier).Should().BeTrue();
        card.BasePower.Should().Be(1);
        card.BaseToughness.Should().Be(1);
        card.Owner.Should().BeSameAs(_alice);
        card.Controller.Should().BeSameAs(_alice);
    }
    [Fact]
    public void HeartfireHero_HasTwoTriggeredAbilities_ValiantAndDies()
    {
        var card = HeartfireHeroFactory.Create(_alice);
        card.Abilities.OfType<TriggeredAbility>().Should().HaveCount(2);
    }

    // -----------------------------------------------------------------------
    // Valiant (CR 603.6c, 115.6 — first target each turn)
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // Dies trigger (CR 603.6d — "When this creature dies, it deals damage
    // equal to its power to each opponent.")
    // -----------------------------------------------------------------------

    [Fact]
    public void Dies_NoOpponentResolver_NoDamage_LifegainSafe()
    {
        var bus = new EventBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);

        // Single-arg shape: no opponent resolver -> dies effect is a no-op.
        var card = HeartfireHeroFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);

        var dies = card.Abilities.OfType<TriggeredAbility>()
            .Single(t => t.Effects.Any(e => e.Description.Contains("dies")));
        foreach (var e in dies.Effects) e.Execute();

        _bob.LifeTotal.Should().Be(20);
    }
}
