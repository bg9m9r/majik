using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// Unit tests for the reusable payment-time mana-colour-substitution primitive
/// (CR 609.4b — "you may spend mana as though it were mana of any color"):
/// <see cref="ManaColorSubstitutionPermission"/> static ability +
/// <see cref="ManaColorSubstitutableManaCost"/> cost.
///
/// This generalizes Robber of the Rich's one-off exile-cast clause into a
/// reusable static permission that the mana-payment path consults, so cards
/// like Agatha's Soul Cauldron ("you may spend mana as though it were mana of
/// any color to activate abilities of creatures you control") can consume it.
/// </summary>
public class ManaColorSubstitutionPermissionTests
{
    private readonly Player _alice = new("Alice", 20);

    // -----------------------------------------------------------------------
    // ManaColorSubstitutionPermission static ability
    // -----------------------------------------------------------------------

    [Fact]
    public void Permission_ExposesPurpose_AndIsActiveOnBattlefield()
    {
        var source = new Artifact("Cauldron", "{2}");
        source.SetOwner(_alice);
        source.SetController(_alice);
        source.SetZone(ZoneType.Battlefield);

        var permission = new ManaColorSubstitutionPermission(
            source, _alice, ManaSpendPurpose.ActivateCreatureAbilities);

        permission.Purpose.Should().Be(ManaSpendPurpose.ActivateCreatureAbilities);
        permission.IsActive().Should().BeTrue("the source artifact is on the battlefield");
    }

    [Fact]
    public void Permission_IsInactive_WhenSourceNotOnBattlefield()
    {
        var source = new Artifact("Cauldron", "{2}");
        source.SetOwner(_alice);
        source.SetController(_alice);
        source.SetZone(ZoneType.Hand);

        var permission = new ManaColorSubstitutionPermission(
            source, _alice, ManaSpendPurpose.ActivateCreatureAbilities);

        permission.IsActive().Should().BeFalse("a static ability only applies from the battlefield (CR 604.1)");
    }

    // -----------------------------------------------------------------------
    // Player-level query helper
    // -----------------------------------------------------------------------

    [Fact]
    public void Query_ReturnsTrue_WhenAnActivePermissionGrantsThePurpose()
    {
        var source = new Artifact("Cauldron", "{2}");
        source.SetOwner(_alice);
        source.SetController(_alice);
        source.SetZone(ZoneType.Battlefield);
        source.AddAbility(new ManaColorSubstitutionPermission(
            source, _alice, ManaSpendPurpose.ActivateCreatureAbilities));
        _alice.Zones.Battlefield.AddCard(source);

        ManaColorSubstitutionPermission
            .PlayerMaySpendAnyColorFor(_alice, ManaSpendPurpose.ActivateCreatureAbilities)
            .Should().BeTrue();
    }

    [Fact]
    public void Query_ReturnsFalse_ForAMismatchedPurpose()
    {
        var source = new Artifact("Cauldron", "{2}");
        source.SetOwner(_alice);
        source.SetController(_alice);
        source.SetZone(ZoneType.Battlefield);
        source.AddAbility(new ManaColorSubstitutionPermission(
            source, _alice, ManaSpendPurpose.ActivateCreatureAbilities));
        _alice.Zones.Battlefield.AddCard(source);

        ManaColorSubstitutionPermission
            .PlayerMaySpendAnyColorFor(_alice, ManaSpendPurpose.CastSpells)
            .Should().BeFalse("the permission only widens the colour requirement for its declared purpose");
    }

    [Fact]
    public void Query_ReturnsFalse_WhenSourceHasLeftTheBattlefield()
    {
        var source = new Artifact("Cauldron", "{2}");
        source.SetOwner(_alice);
        source.SetController(_alice);
        source.AddAbility(new ManaColorSubstitutionPermission(
            source, _alice, ManaSpendPurpose.ActivateCreatureAbilities));
        // Source is in hand, not on the battlefield.
        source.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(source);

        ManaColorSubstitutionPermission
            .PlayerMaySpendAnyColorFor(_alice, ManaSpendPurpose.ActivateCreatureAbilities)
            .Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    // ManaColorSubstitutableManaCost — honours the permission at payment time
    // -----------------------------------------------------------------------

    [Fact]
    public void Cost_WithoutPermission_RequiresTheExactColour()
    {
        // Off-colour mana floating: 1 red. Cost is {G}.
        _alice.AddManaToPool(ManaCost.Parse("R"));
        var cost = new ManaColorSubstitutableManaCost(
            ManaCost.Parse("G"), _alice, ManaSpendPurpose.ActivateCreatureAbilities);

        cost.CanPay(_alice).Should().BeFalse(
            "without an active substitution permission, a green pip needs green mana");
    }

    [Fact]
    public void Cost_WithActivePermission_AcceptsAnyColour()
    {
        // Off-colour mana floating: 1 red. Cost is {G}.
        _alice.AddManaToPool(ManaCost.Parse("R"));

        var source = new Artifact("Cauldron", "{2}");
        source.SetOwner(_alice);
        source.SetController(_alice);
        source.SetZone(ZoneType.Battlefield);
        source.AddAbility(new ManaColorSubstitutionPermission(
            source, _alice, ManaSpendPurpose.ActivateCreatureAbilities));
        _alice.Zones.Battlefield.AddCard(source);

        var cost = new ManaColorSubstitutableManaCost(
            ManaCost.Parse("G"), _alice, ManaSpendPurpose.ActivateCreatureAbilities);

        cost.CanPay(_alice).Should().BeTrue(
            "the permission folds the green pip to generic so red mana qualifies (CR 609.4b)");

        cost.Pay(_alice);

        _alice.ManaPool.Total.Should().Be(0,
            "the red mana was spent on the {G} pip via the colour-substitution permission");
    }

    // -----------------------------------------------------------------------
    // The ability-cost spend context (the seam every activation reads)
    // -----------------------------------------------------------------------

    private Artifact BattlefieldCauldron(Player owner)
    {
        var source = new Artifact("Cauldron", "{2}");
        source.SetOwner(owner);
        source.SetController(owner);
        source.SetZone(ZoneType.Battlefield);
        source.AddAbility(new ManaColorSubstitutionPermission(
            source, owner, ManaSpendPurpose.ActivateCreatureAbilities));
        owner.Zones.Battlefield.AddCard(source);
        return source;
    }

    private static Creature BattlefieldCreature(Player controller)
    {
        var creature = new Creature("Bear", "{1}{G}", 2, 2);
        creature.SetOwner(controller);
        creature.SetController(controller);
        creature.SetZone(ZoneType.Battlefield);
        controller.Zones.Battlefield.AddCard(creature);
        return creature;
    }

    [Fact]
    public void AbilityCostContext_OfACreatureTheHolderControls_SpendsAsAnyColour_ForEveryManaCost()
    {
        BattlefieldCauldron(_alice);
        var creature = BattlefieldCreature(_alice);
        var spend = Majik.Core.Mana.ManaSpendContext.ForAbilityCost(creature);

        spend.SpendsAsAnyColor.Should().BeTrue();
        new ManaCostCost("{R}").CostFor(_alice, spend).Red.Should().Be(0, "the coloured pip folds into generic");
        new ManaCostCost("{R}").CostFor(_alice, spend).Generic.Should().Be(1);
        _alice.AddManaToPool(ManaCost.Parse("G"));
        new ManaCostCost("{R}").CanPay(_alice, spend).Should().BeTrue();
        new ManaCostCost("{R}").CanPay(_alice, Majik.Core.Mana.ManaSpendContext.None).Should().BeFalse(
            "outside an ability of a creature the {R} stays red");
    }

    [Fact]
    public void AbilityCostContext_DoesNotApply_ToAnOpponentsCreature_ANonCreature_OrWithoutThePermission()
    {
        var bob = new Player("Bob", 20);
        BattlefieldCauldron(_alice);
        var opposing = BattlefieldCreature(bob);
        var artifact = new Artifact("Rock", "{1}");
        artifact.SetOwner(_alice);
        artifact.SetController(_alice);
        artifact.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(artifact);

        Majik.Core.Mana.ManaSpendContext.ForAbilityCost(opposing).SpendsAsAnyColor.Should().BeFalse("not a creature you control");
        Majik.Core.Mana.ManaSpendContext.ForAbilityCost(artifact).SpendsAsAnyColor.Should().BeFalse("not a creature");
        Majik.Core.Mana.ManaSpendContext.ForAbilityCost(BattlefieldCreature(bob)).SpendsAsAnyColor.Should().BeFalse();
        Majik.Core.Mana.ManaSpendContext.ForSpell(new Majik.Core.Mana.ProspectiveSpell(BattlefieldCreature(_alice), _alice))
            .SpendsAsAnyColor.Should().BeFalse("not an ability");
    }
}
