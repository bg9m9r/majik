using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="PacifismFactory"/>.
///
/// Card: Pacifism — Enchantment — Aura {1}{W} (Tempest et al.).
///   "Enchant creature."
///   "Enchanted creature can't attack or block."
///
/// Covers:
///   - Identity: {1}{W} Enchantment — Aura.
///   - NamedCardFactory dispatch.
///   - BuildSpellDefinition: legal candidates are creatures only
///     (CR 702.5b — "Enchant creature").
/// </summary>
[Trait("Color", "W")]
public class PacifismFactoryTests
{
    private readonly Player _alice = new("Alice", 20);

    // -----------------------------------------------------------------------
    // Identity
    // -----------------------------------------------------------------------

    [Fact]
    public void Pacifism_Identity()
    {
        var p = PacifismFactory.Create(_alice);

        p.Name.Should().Be("Pacifism");
        p.ManaCost.Should().Be("{1}{W}");
        p.HasType(CardType.Enchantment).Should().BeTrue();
        p.HasSubtype(CardSubtype.Aura).Should().BeTrue();
        p.IsAura.Should().BeTrue();
        p.Owner.Should().BeSameAs(_alice);
        p.Controller.Should().BeSameAs(_alice);
    }
    // -----------------------------------------------------------------------
    // BuildSpellDefinition — candidate filter
    // -----------------------------------------------------------------------

    [Fact]
    public void BuildSpellDefinition_OnlyCreaturesAreLegalTargets()
    {
        var pacifism = PacifismFactory.Create(_alice);

        var creature = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        creature.SetOwner(_alice);
        creature.SetController(_alice);
        _alice.Zones.Battlefield.AddCard(creature);
        creature.SetZone(ZoneType.Battlefield);

        var land = new Land("Plains");
        var artifact = new Artifact("Mox Pearl", "{0}");

        var battlefield = new Permanent[] { creature, land, artifact };
        var def = PacifismFactory.BuildSpellDefinition(pacifism, battlefield);

        def.TargetRequests.Should().HaveCount(1);
        var candidates = def.TargetRequests[0].LegalCandidates.Cast<Permanent>().ToList();

        candidates.Should().Contain(creature, "creatures are legal Enchant-creature targets");
        candidates.Should().NotContain(land, "lands are not creatures");
        candidates.Should().NotContain(artifact, "artifacts are not creatures");
    }
}
