using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="GrimLavamancerFactory"/>.
///
/// Grim Lavamancer (Torment, {R}):
///   Creature — Human Wizard 1/1.
///   "{R}, {T}, Exile two cards from your graveyard: This creature deals
///    2 damage to any target."
///
/// Covers:
///   - Identity (Human Wizard 1/1, {R}, owner/controller).
///   - <see cref="NamedCardFactory"/> dispatch.
///   - Activated ability shape: {R} mana cost + tap cost + one any-target
///     request (CR 602).
///   - Resolution: 2 damage to player / creature / planeswalker target
///     (CR 306.7 loyalty route); exactly two graveyard cards exiled
///     (CR 601-style exile cost paid in the resolve closure).
///   - Guard: with fewer than two graveyard cards, the body is a no-op
///     (the cost can't be paid).
/// </summary>
[Trait("Color", "R")]
public class GrimLavamancerFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private static Creature Fuel(Player owner, string name)
    {
        var c = new Creature(name, "{1}", 1, 1);
        c.SetOwner(owner);
        c.SetController(owner);
        owner.Zones.Graveyard.AddCard(c);
        c.SetZone(ZoneType.Graveyard);
        return c;
    }

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void GrimLavamancer_Identity()
    {
        var gl = GrimLavamancerFactory.Create(_alice);

        gl.Name.Should().Be("Grim Lavamancer");
        gl.ManaCost.Should().Be("{R}");
        gl.HasType(CardType.Creature).Should().BeTrue();
        gl.HasSubtype(CardSubtype.Human).Should().BeTrue();
        gl.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        gl.BasePower.Should().Be(1);
        gl.BaseToughness.Should().Be(1);
        gl.Owner.Should().BeSameAs(_alice);
        gl.Controller.Should().BeSameAs(_alice);
    }
    // -----------------------------------------------------------------------
    // Activated ability shape
    // -----------------------------------------------------------------------

    [Fact]
    public void GrimLavamancer_ActivatedAbility_HasManaAndTap_OneAnyTarget()
    {
        var gl = GrimLavamancerFactory.Create(_alice);

        var ability = gl.Abilities.OfType<ActivatedAbility>().Single();

        ability.Costs.OfType<ManaCostCost>().Should().ContainSingle(
            "the ping ability has a {R} mana cost");
        ability.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the ability has a {T} cost");
        ability.Costs.OfType<AdditionalCost>()
            .Should().NotContain(c => c.CostType == AdditionalCostType.Sacrifice,
                "Grim Lavamancer does not sacrifice itself.");

        ability.TargetRequests.Should().HaveCount(1);
        ability.TargetRequests[0].MinTargets.Should().Be(1);
        ability.TargetRequests[0].MaxTargets.Should().Be(1);
        ability.TargetRequests[0].Description.Should().Contain("any target");
    }

    // -----------------------------------------------------------------------
    // Resolution
    // -----------------------------------------------------------------------

    [Fact]
    public void Activate_Ping_DealsTwoToPlayer_ExileIsTheChosenCost()
    {
        var gl = GrimLavamancerFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(gl);
        gl.SetZone(ZoneType.Battlefield);

        var f1 = Fuel(_alice, "Fuel A");
        var f2 = Fuel(_alice, "Fuel B");
        var f3 = Fuel(_alice, "Fuel C");

        var ability = gl.Abilities.OfType<ActivatedAbility>().Single();
        // CR 602.2b — the exile is a cost: the player chooses the two cards and
        // it is paid at activation, not by the effect.
        var exile = ability.Costs.OfType<ExileGraveyardCardsCost>().Single();
        exile.CardCount.Should().Be(2);
        exile.ChooseCards(new ICard[] { f1, f3 });
        exile.Pay(_alice);
        _alice.Zones.Exile.GetCards().Should().BeEquivalentTo(new ICard[] { f1, f3 });
        _alice.Zones.Graveyard.GetCards().Should().Equal(f2);

        ability.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { _bob },
        });
        ability.Resolve();

        _bob.LifeTotal.Should().Be(18, "2 damage to Bob");
        _alice.Zones.Graveyard.GetCards().Should().Equal(new ICard[] { f2 }, "the effect exiles nothing more");
    }

    [Fact]
    public void Activate_Ping_DealsTwoToCreatureTarget()
    {
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bears.SetOwner(_bob);
        bears.SetController(_bob);
        _bob.Zones.Battlefield.AddCard(bears);
        bears.SetZone(ZoneType.Battlefield);

        var gl = GrimLavamancerFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(gl);
        gl.SetZone(ZoneType.Battlefield);
        Fuel(_alice, "Fuel A");
        Fuel(_alice, "Fuel B");

        var ability = gl.Abilities.OfType<ActivatedAbility>().Single();
        ability.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { bears },
        });

        ability.Resolve();

        bears.Damage.Should().Be(2, "2 marked damage on the bears");
    }

    [Fact]
    public void Activate_Ping_PlaneswalkerTarget_RoutesToLoyaltyRemoval()
    {
        // CR 306.7 — damage to a planeswalker removes loyalty counters.
        var pw = new Planeswalker("Test Walker", "{3}", startingLoyalty: 4,
            subtypes: new[] { CardSubtype.Chandra });
        pw.SetOwner(_bob);
        pw.SetController(_bob);
        _bob.Zones.Battlefield.AddCard(pw);
        pw.SetZone(ZoneType.Battlefield);

        var gl = GrimLavamancerFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(gl);
        gl.SetZone(ZoneType.Battlefield);
        Fuel(_alice, "Fuel A");
        Fuel(_alice, "Fuel B");

        var ability = gl.Abilities.OfType<ActivatedAbility>().Single();
        ability.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { pw },
        });

        ability.Resolve();

        pw.Loyalty.Should().Be(2, "2 loyalty counters removed (4 - 2)");
    }

    [Fact]
    public void Activate_Ping_CannotBePaid_WithFewerThanTwoGraveyardCards()
    {
        // CR 602.2b / 601.2h — with one card in the graveyard the cost can't
        // be paid, so the ability can't be activated.
        var gl = GrimLavamancerFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(gl);
        gl.SetZone(ZoneType.Battlefield);
        Fuel(_alice, "Lonely Fuel");

        var ability = gl.Abilities.OfType<ActivatedAbility>().Single();
        ability.Costs.OfType<ExileGraveyardCardsCost>().Single().CanPay(_alice).Should().BeFalse();
        Fuel(_alice, "Second Fuel");
        ability.Costs.OfType<ExileGraveyardCardsCost>().Single().CanPay(_alice).Should().BeTrue();
    }
}
