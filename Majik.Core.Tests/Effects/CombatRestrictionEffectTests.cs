using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Effects;

public class CombatRestrictionEffectTests
{
    private readonly TestGame _game = new();

    // The blocker sits across the table; everything else is Alice's. A placed
    // creature has no summoning sickness, so it can attack and block.
    private (Player owner, Creature c) MakeCreature(string name, int pow = 2, int tou = 2)
    {
        var owner = name == "Blocker" ? _game.Bob : _game.Alice;
        var card = _game.Place(owner, new Creature(name, "", pow, tou, subtypes: new[] { CardSubtype.Bear }));
        return (owner, card);
    }

    [Fact]
    public void HasRestriction_TargetedEffect_AppliesOnlyToTarget()
    {
        var svc = _game.Services.Effects;
        var (_, a) = MakeCreature("A");
        var (_, b) = MakeCreature("B");

        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBlock, a));

        svc.HasRestriction(a, CombatRestriction.CannotBlock).Should().BeTrue();
        svc.HasRestriction(b, CombatRestriction.CannotBlock).Should().BeFalse();
    }

    [Fact]
    public void HasRestriction_MassEffect_AppliesToEveryCreature()
    {
        var svc = _game.Services.Effects;
        var (_, a) = MakeCreature("A");
        var (_, b) = MakeCreature("B");

        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBlock, target: null));

        svc.HasRestriction(a, CombatRestriction.CannotBlock).Should().BeTrue();
        svc.HasRestriction(b, CombatRestriction.CannotBlock).Should().BeTrue();
    }

    [Fact]
    public void HasRestriction_DistinctRestrictions_DoNotCrossContaminate()
    {
        var svc = _game.Services.Effects;
        var (_, a) = MakeCreature("A");

        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBlock, a));

        svc.HasRestriction(a, CombatRestriction.CannotBlock).Should().BeTrue();
        svc.HasRestriction(a, CombatRestriction.CannotAttack).Should().BeFalse();
        svc.HasRestriction(a, CombatRestriction.CannotBeBlocked).Should().BeFalse();
    }

    [Fact]
    public void HasRestriction_ExpiresAtEndOfTurn()
    {
        var svc = _game.Services.Effects;
        var (_, a) = MakeCreature("A");

        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBlock, a));
        svc.HasRestriction(a, CombatRestriction.CannotBlock).Should().BeTrue();

        svc.ExpireEndOfTurn();
        svc.HasRestriction(a, CombatRestriction.CannotBlock).Should().BeFalse();
    }

    [Fact]
    public void CombatValidator_CanBlock_FalseWhenCannotBlockEffectActive()
    {
        var svc = _game.Services.Effects;
        var (defender, blocker) = MakeCreature("Blocker");
        var (attackerOwner, attackerCreature) = MakeCreature("Attacker");
        var attacker = new Attacker(attackerCreature, defender);

        var v = new CombatValidator(svc);
        v.CanBlock(blocker, attacker, defender).Should().BeTrue(); // baseline

        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBlock, blocker));
        v.CanBlock(blocker, attacker, defender).Should().BeFalse();
    }

    [Fact]
    public void CombatValidator_CanBlock_FalseWhenAttackerHasCannotBeBlocked()
    {
        var svc = _game.Services.Effects;
        var (defender, blocker) = MakeCreature("Blocker");
        var (_, attackerCreature) = MakeCreature("Attacker");
        var attacker = new Attacker(attackerCreature, defender);

        var v = new CombatValidator(svc);
        v.CanBlock(blocker, attacker, defender).Should().BeTrue();

        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBeBlocked, attackerCreature));
        v.CanBlock(blocker, attacker, defender).Should().BeFalse();
    }

    [Fact]
    public void CombatValidator_CanAttack_FalseWhenCannotAttackEffectActive()
    {
        var svc = _game.Services.Effects;
        var (active, attacker) = MakeCreature("Attacker");

        var v = new CombatValidator(svc);
        v.CanAttack(attacker, active).Should().BeTrue();

        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotAttack, attacker));
        v.CanAttack(attacker, active).Should().BeFalse();
    }
}
