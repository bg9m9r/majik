using FluentAssertions;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Planeswalker = Majik.Core.Cards.Planeswalker;
using Majik.TestSupport;

public class AttackRestrictionTests
{
    private readonly TestGame _game = new(carol: new());
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void GhostlyPrison_CostsTwoForEachCreatureAttackingItsController()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice });

        var restriction = PayPerAttackerRestriction.FlatMana(_bob, ManaCost.Parse("2"));
        var reg = new AttackRestrictionRegistry();
        reg.Register(restriction);

        reg.CostToAttack(bear, _bob).Should().Be(2);
    }

    [Fact]
    public void GhostlyPrison_DoesNotAffectAttacksOnOtherPlayers()
    {
        var carl = _game.Carol;
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice });

        var restriction = PayPerAttackerRestriction.FlatMana(_bob, ManaCost.Parse("2"));
        var reg = new AttackRestrictionRegistry();
        reg.Register(restriction);

        reg.CostToAttack(bear, carl).Should().Be(0);
    }

    // CR 508.1h — every cost in force on one attacker adds up.
    [Fact]
    public void TheCostsOfSeveralRestrictions_AddUp()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice });
        var reg = new AttackRestrictionRegistry();
        reg.Register(PayPerAttackerRestriction.FlatMana(_bob, ManaCost.Parse("2")));
        reg.Register(PayPerAttackerRestriction.FlatMana(_bob, ManaCost.Parse("1")));

        reg.CostToAttack(bear, _bob).Should().Be(3);
    }

    // ------------------------------------------------------------------
    // CR 711 / 508.1g — a "protects you or planeswalkers you control"
    // paywall (Sphere of Safety / Norn's Annex) must protect an EFFECTIVE
    // planeswalker too: a creature-front transform DFC flipped to its
    // planeswalker back carries a transient loyalty body
    // (IsEffectivePlaneswalker) without re-classing the C# instance. The
    // defender-side combat checks (Combat.TargetPlaneswalker,
    // CombatValidator.CanAttackPlaneswalker, DamageIntent.TargetPlaneswalker)
    // were already widened Planeswalker->Permanent; this is the symmetric
    // hole on the attack-restriction side.
    // ------------------------------------------------------------------

    [Fact]
    public void ProtectsPlaneswalkers_ProtectsRealPlaneswalker()
    {
        var jace = _game.Place(_bob, new Planeswalker("Jace", "1UU", 3)
        { Owner = _bob, Controller = _bob });
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice });

        var restriction = PayPerAttackerRestriction.Dynamic(
            _bob, () => ManaCost.Parse("2"), protectsPlaneswalkers: true);
        var reg = new AttackRestrictionRegistry();
        reg.Register(restriction);

        reg.CostToAttack(bear, jace).Should().Be(2);
    }

    [Fact]
    public void ProtectsPlaneswalkers_ProtectsEffectivePlaneswalker()
    {
        // Creature-front DFC flipped to a PW back: a Creature instance carrying
        // a transient loyalty body (CR 711) — IsEffectivePlaneswalker(), not a
        // Planeswalker subclass instance.
        var flippedDfc = _game.Place(_bob, new Creature("Ral, Leyline Prodigy", "2UR", 0, 0)
        { Owner = _bob, Controller = _bob });
        flippedDfc.SetTransientLoyalty(2);
        flippedDfc.IsEffectivePlaneswalker().Should().BeTrue();

        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice });

        var restriction = PayPerAttackerRestriction.Dynamic(
            _bob, () => ManaCost.Parse("2"), protectsPlaneswalkers: true);
        var reg = new AttackRestrictionRegistry();
        reg.Register(restriction);

        reg.CostToAttack(bear, flippedDfc).Should().Be(2,
            "a 'protects planeswalkers you control' paywall must guard an effective planeswalker too");
    }

    [Fact]
    public void ProtectsPlaneswalkers_DoesNotProtectEffectivePlaneswalkerOfAnotherController()
    {
        // Effective PW controlled by the ATTACKER's controller, not the
        // protected player — the paywall must not apply.
        var myWalker = _game.Place(_alice, new Creature("My Flipped DFC", "2UR", 0, 0)
        { Owner = _alice, Controller = _alice });
        myWalker.SetTransientLoyalty(2);

        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice });

        var restriction = PayPerAttackerRestriction.Dynamic(
            _bob, () => ManaCost.Parse("2"), protectsPlaneswalkers: true);
        var reg = new AttackRestrictionRegistry();
        reg.Register(restriction);

        reg.CostToAttack(bear, myWalker).Should().Be(0);
    }
}
