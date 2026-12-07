using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4618 — the combat manager deals its damage through the one damage funnel,
/// so the source's keywords apply (CR 120.3, 702.2b, 702.15b).
/// </summary>
public sealed class CombatManagerDamageFunnelTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void LifelinkAndDeathtouch_ApplyToDamageTheCombatManagerDeals()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var attacker = Creature("Attacker", alice, 2, 2, "Lifelink", "Deathtouch");
        var blocker = Creature("Blocker", bob, 1, 5);
        var combat = new CombatManager();
        combat.StartCombat(alice);
        combat.DeclareAttackers(alice, new[] { new AttackerDeclaration(attacker, bob) });
        combat.DeclareBlockers(bob, new[] { new BlockerDeclaration(blocker, combat.CurrentCombat!.Attackers[0]) });

        combat.AssignCombatDamage();

        blocker.Damage.Should().Be(2);
        blocker.MarkedForDestructionByDeathtouch.Should().BeTrue();
        alice.LifeTotal.Should().Be(22);
    }

    private Creature Creature(string name, Player owner, int power, int toughness, params string[] keywords)
    {
        var creature = new Creature(name, "1", power, toughness);
        creature.SetOwner(owner);
        creature.SetController(owner);
        _game.Place(owner, creature);
        creature.HasSummoningSickness = false;
        foreach (var keyword in keywords) creature.AddAbility(new KeywordAbility(keyword, creature, owner));
        return creature;
    }
}
