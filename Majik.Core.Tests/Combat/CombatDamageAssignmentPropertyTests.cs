using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4125 — CR 510.1: over random boards, every creature that deals combat
/// damage deals all of it. An unblocked attacker, or a blocked one with a
/// blocker left, assigns exactly its power; a blocker assigns its power to
/// the attacker it blocks. Without trample nothing reaches the player from a
/// blocked attacker; with trample each blocker gets at least lethal before
/// any reaches the player (CR 702.19b). The assignment reads the creatures
/// before any damage: dealing it afterwards does not change it.
/// </summary>
public class CombatDamageAssignmentPropertyTests
{
    private const int Boards = 500;

    private static Creature Make(Player p, string name, System.Random rng, bool attacker)
    {
        var c = new Creature(name, "{1}", rng.Next(0, 7), rng.Next(1, 7));
        c.SetOwner(p);
        c.SetController(p);
        c.SetZone(ZoneType.Battlefield);
        if (attacker && rng.Next(100) < 30) c.AddAbility(new KeywordAbility("Trample", c, p));
        if (rng.Next(100) < 15) c.AddAbility(new KeywordAbility("Deathtouch", c, p));
        if (rng.Next(100) < 20) c.MarkDamage(rng.Next(0, c.Toughness));
        p.Zones.Battlefield.AddCard(c);
        return c;
    }

    [Fact]
    public void EveryCreature_AssignsAllItsDamage_AndTrampleOnlyPastLethal()
    {
        var rng = new System.Random(4125);
        for (var board = 0; board < Boards; board++)
        {
            var alice = new Player("Alice");
            var bob = new Player("Bob");
            var attackers = new List<CombatDamageAssignment.AttackingCreature>();
            for (var i = 0; i < rng.Next(1, 4); i++)
            {
                var a = Make(alice, $"A{i}", rng, attacker: true);
                var blockers = Enumerable.Range(0, rng.Next(0, 4)).Select(j => (Permanent)Make(bob, $"B{i}{j}", rng, attacker: false)).ToList();
                attackers.Add(new CombatDamageAssignment.AttackingCreature(a, bob, blockers, blockers.Count > 0));
            }

            var assigned = CombatDamageAssignment.Assign(attackers, _ => true, bob);

            foreach (var a in attackers)
            {
                var power = Math.Max(0, a.Attacker.GetEffectivePower());
                var mine = assigned.Where(d => ReferenceEquals(d.Source, a.Attacker)).ToList();
                mine.Sum(d => d.Amount).Should().Be(power, $"board {board}: {a.Attacker.Name} assigns all its damage (CR 510.1)");
                mine.Should().OnlyContain(d => d.Amount > 0);
                var trample = CombatAbilities.HasTrample(a.Attacker);
                if (a.WasBlocked && !trample)
                    mine.Should().NotContain(d => d.Target is Player, $"board {board}: no trample, nothing reaches the player");
                if (a.WasBlocked && trample && mine.Any(d => d.Target is Player))
                {
                    foreach (var b in a.Blockers)
                    {
                        var lethal = CombatAbilities.HasDeathtouch(a.Attacker) ? 1 : Math.Max(1, b.GetEffectiveToughness() - b.MarkedDamage);
                        mine.Where(d => ReferenceEquals(d.Target, b)).Sum(d => d.Amount).Should().BeGreaterThanOrEqualTo(lethal,
                            $"board {board}: lethal to each blocker before the player (CR 702.19b)");
                    }
                }
                foreach (var b in a.Blockers)
                {
                    var bp = b.GetEffectivePower();
                    assigned.Where(d => ReferenceEquals(d.Source, b)).Sum(d => d.Amount).Should().Be(Math.Max(0, bp),
                        $"board {board}: blocker {b.Name} assigns its power to the attacker it blocks");
                }
            }

            // Dealing the damage afterwards does not change what was assigned.
            var before = assigned.Select(d => (d.Source, d.Target, d.Amount)).ToList();
            foreach (var d in assigned)
                if (d.Target is Permanent t) t.Counters.Add(Majik.Core.Counters.CounterType.MinusOneMinusOne, d.Amount);
            assigned.Select(d => (d.Source, d.Target, d.Amount)).Should().Equal(before);
        }
    }
}
