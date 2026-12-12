using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="RancorFactory"/>.
///
/// Card: Rancor — Enchantment — Aura {G} (Urza's Legacy).
///   "Enchant creature"
///   "Enchanted creature gets +2/+0 and has trample."
///   "When this Aura is put into a graveyard from the battlefield, return it
///    to its owner's hand."
///
/// Covers:
///   - Identity / dispatch (Enchantment — Aura, {G}).
///   - "Enchant creature" cast-time target predicate filters non-creatures.
///   - Dies trigger gates on Battlefield → Graveyard for this card only.
/// </summary>
public class RancorTests
{
    private readonly Player _alice = new("Alice", 20);

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Rancor_Identity()
    {
        var c = RancorFactory.Create(_alice);

        c.Name.Should().Be("Rancor");
        c.ManaCost.Should().Be("{G}");
        c.HasType(CardType.Enchantment).Should().BeTrue();
        c.HasSubtype(CardSubtype.Aura).Should().BeTrue();
    }

    [Fact]
    public void NamedCardFactory_Dispatches_Rancor()
    {
        var card = NamedCardFactory.Create("Rancor", _alice);

        card.Should().BeOfType<Enchantment>();
        card.Name.Should().Be("Rancor");
        card.HasSubtype(CardSubtype.Aura).Should().BeTrue();
    }

    // -----------------------------------------------------------------------
    // "Enchant creature" target predicate
    // -----------------------------------------------------------------------

    [Fact]
    public void BuildSpellDefinition_FiltersToCreatures()
    {
        var rancor = RancorFactory.Create(_alice);

        var bear = NewCreatureOnBattlefield("Bear");
        var land = new Land("Forest");
        var pacifism = new Enchantment("Pacifism", "{1}{W}",
            supertypes: null, subtypes: new[] { CardSubtype.Aura });

        var battlefield = new Permanent[] { bear, land, pacifism };
        var def = RancorFactory.BuildSpellDefinition(rancor, battlefield);

        def.TargetRequests.Should().HaveCount(1);
        var candidates = def.TargetRequests[0].LegalCandidates.Cast<Permanent>().ToList();

        candidates.Should().Contain(bear);
        candidates.Should().NotContain(land);
        candidates.Should().NotContain(pacifism);
    }

    // -----------------------------------------------------------------------
    // Dies trigger — Battlefield → Graveyard for THIS card only
    // -----------------------------------------------------------------------

    [Fact]
    public void Rancor_DiesTrigger_GatesOnSelfFromBattlefieldToGraveyard()
    {
        var rancor = RancorFactory.Create(_alice);
        var other = new Enchantment("Pacifism", "{1}{W}",
            supertypes: null, subtypes: new[] { CardSubtype.Aura }) { Owner = _alice };

        // Active-zones guard: Battlefield + Graveyard. Place on battlefield so
        // the predicate's zone-guard passes (Mosswood / Wurmcoil posture).
        PlaceOnBattlefield(rancor, _alice);

        var trigger = rancor.Abilities.OfType<TriggeredAbility>().Single();

        trigger.IsTriggered(new CardMovedEvent(rancor, ZoneType.Battlefield, ZoneType.Graveyard))
            .Should().BeTrue("self battlefield → graveyard is the 'put into a graveyard from the battlefield' event");
        trigger.IsTriggered(new CardMovedEvent(other, ZoneType.Battlefield, ZoneType.Graveyard))
            .Should().BeFalse("another aura dying does not fire this trigger");
        trigger.IsTriggered(new CardMovedEvent(rancor, ZoneType.Battlefield, ZoneType.Exile))
            .Should().BeFalse("battlefield → exile is not 'put into a graveyard'");
        trigger.IsTriggered(new CardMovedEvent(rancor, ZoneType.Hand, ZoneType.Graveyard))
            .Should().BeFalse("hand → graveyard (discard) is not 'from the battlefield'");
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private Creature NewCreatureOnBattlefield(string name)
    {
        var c = new Creature(name, "{1}{G}", 2, 2);
        c.SetOwner(_alice);
        c.SetController(_alice);
        _alice.Zones.Battlefield.AddCard(c);
        c.SetZone(ZoneType.Battlefield);
        return c;
    }

    private static void PlaceOnBattlefield(Enchantment aura, Player owner)
    {
        owner.Zones.Battlefield.AddCard(aura);
        aura.SetZone(ZoneType.Battlefield);
    }
}
