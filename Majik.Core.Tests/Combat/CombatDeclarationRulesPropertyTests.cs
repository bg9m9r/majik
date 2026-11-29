using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #3674 — the declaration rules against their definition (CR 508.1c-d,
/// 509.1b-c): a declaration is legal iff it breaks no restriction and no
/// restriction-respecting declaration obeys more requirements. Small generated
/// boards are checked exhaustively against a brute-force reading of that
/// definition, and every repair (what a bot seat's illegal declaration is
/// replaced by) must be legal.
/// </summary>
public class CombatDeclarationRulesPropertyTests
{
    private const int Boards = 400;

    private static Creature Make(Player p, string name, System.Random rng, (string Keyword, int Percent)[] options)
    {
        var c = new Creature(name, "{1}", 2, 2);
        c.SetOwner(p);
        c.SetController(p);
        c.SetZone(ZoneType.Battlefield);
        c.ClearSummoningSickness();
        foreach (var (k, pct) in options)
        {
            if (rng.Next(100) >= pct) continue;
            c.AddAbility(k == "CantBeBlockedExceptByMinBlockers"
                ? new KeywordAbility(k, c, p, arg: 3)
                : new KeywordAbility(k, c, p));
        }
        p.Zones.Battlefield.AddCard(c);
        return c;
    }

    private static readonly (string, int)[] AttackerKeywords =
    {
        ("Flying", 30), ("Menace", 25), ("MustBeBlockedByAllAble", 45), ("CantBeBlockedExceptByMinBlockers", 8),
    };

    private static readonly (string, int)[] BlockerKeywords =
    {
        ("Flying", 15), ("Reach", 15), ("CantBlockAlone", 35), ("CanBlockOnlyFlying", 8), ("CantBlock", 5),
    };

    // ---- brute-force reading of CR 509.1b-c -----------------------------

    private static bool BruteRestrictionsOk(BlockPlan plan, IReadOnlyList<Permanent> attackers)
    {
        foreach (var d in plan.Blockers)
            if (!BlockLegality.CanBlock(d.Blocker, d.Attacker, out _)) return false;
        foreach (var a in attackers)
        {
            var n = plan.Blockers.Count(d => ReferenceEquals(d.Attacker, a));
            var min = Math.Max(Majik.Core.Combat.CombatAbilities.HasMenace(a) ? 2 : 1,
                Majik.Core.Combat.CombatAbilities.GetMinBlockerRestriction(a) ?? 1);
            if (n > 0 && n < min) return false;
        }
        if (plan.Blockers.Count == 1
            && plan.Blockers[0].Blocker.Abilities.OfType<KeywordAbility>().Any(k => k.Keyword == "CantBlockAlone"))
            return false;
        return true;
    }

    private static int BruteObeyed(BlockPlan plan) =>
        plan.Blockers.Count(d => Majik.Core.Combat.CombatAbilities.MustBeBlockedByAllAble(d.Attacker));

    private static IEnumerable<BlockPlan> AllBlockPlans(IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> blockers)
    {
        var choice = new int[blockers.Count]; // -1 = no block
        Array.Fill(choice, -1);
        while (true)
        {
            var decls = new List<BlockerDeclaration>();
            for (var i = 0; i < blockers.Count; i++)
                if (choice[i] >= 0) decls.Add(new BlockerDeclaration(blockers[i], attackers[choice[i]]));
            yield return new BlockPlan(decls);
            var j = 0;
            while (j < choice.Length && ++choice[j] >= attackers.Count) { choice[j] = -1; j++; }
            if (j == choice.Length) yield break;
        }
    }

    [Fact]
    public void Blocks_LegalExactlyWhenNoRestrictionIsBroken_AndTheMostRequirementsAreObeyed()
    {
        var rng = new System.Random(3674);
        var checkedPlans = 0;
        var boardsWithRequirements = 0;
        for (var board = 0; board < Boards; board++)
        {
            var alice = new Player("Alice", 20);
            var bob = new Player("Bob", 20);
            var attackers = Enumerable.Range(0, rng.Next(1, 4))
                .Select(i => (Permanent)Make(alice, $"A{i}", rng, AttackerKeywords)).ToList();
            var blockers = Enumerable.Range(0, rng.Next(1, 6))
                .Select(i => (Permanent)Make(bob, $"B{i}", rng, BlockerKeywords)).ToList();

            var plans = AllBlockPlans(attackers, blockers).ToList();
            var legalByRestriction = plans.Where(p => BruteRestrictionsOk(p, attackers)).ToList();
            var max = legalByRestriction.Max(BruteObeyed);
            if (max > 0) boardsWithRequirements++;

            CombatDeclarationRules.MaxBlockRequirements(attackers, blockers, null)
                .Should().Be(max, $"board {board}: the most requirements a restriction-respecting declaration obeys");

            foreach (var plan in plans)
            {
                var expected = BruteRestrictionsOk(plan, attackers) && BruteObeyed(plan) == max;
                var reason = CombatDeclarationRules.ValidateBlocks(plan, attackers, blockers, null);
                (reason is null).Should().Be(expected, $"board {board}, plan {Describe(plan)}: {reason}");

                var repaired = CombatDeclarationRules.RepairBlocks(plan, attackers, blockers, null);
                CombatDeclarationRules.ValidateBlocks(repaired, attackers, blockers, null)
                    .Should().BeNull($"board {board}: the repair of {Describe(plan)} is {Describe(repaired)}");
                if (expected) repaired.Blockers.Should().BeEquivalentTo(plan.Blockers, "a legal declaration is kept as it is");
                checkedPlans++;
            }
        }
        checkedPlans.Should().BeGreaterThan(10_000);
        boardsWithRequirements.Should().BeGreaterThan(Boards / 4, "the generator must produce Lure-style boards");
    }

    // ---- attacks -----------------------------------------------------------

    private static readonly (string, int)[] AttackKeywords =
    {
        ("AttacksEachCombat", 40), ("CantAttackAlone", 40),
    };

    [Fact]
    public void Attacks_LegalExactlyWhenNoRestrictionIsBroken_AndTheMostRequirementsAreObeyed()
    {
        var rng = new System.Random(5081);
        for (var board = 0; board < Boards; board++)
        {
            var alice = new Player("Alice", 20);
            var bob = new Player("Bob", 20);
            var players = new[] { alice, bob };
            var eligible = Enumerable.Range(0, rng.Next(1, 6))
                .Select(i => (Permanent)Make(alice, $"C{i}", rng, AttackKeywords)).ToList();

            bool RestrictionsOk(CombatPlan p) =>
                !(p.Attackers.Count == 1 && p.Attackers[0].Attacker.Abilities.OfType<KeywordAbility>().Any(k => k.Keyword == "CantAttackAlone"));
            int Obeyed(CombatPlan p) => p.Attackers.Count(d => Majik.Core.Combat.CombatAbilities.MustAttackEachCombat(d.Attacker));

            var plans = new List<CombatPlan>();
            for (var mask = 0; mask < 1 << eligible.Count; mask++)
                plans.Add(new CombatPlan(eligible.Where((_, i) => (mask & (1 << i)) != 0)
                    .Select(c => new AttackerDeclaration(c, bob)).ToList()));
            var max = plans.Where(RestrictionsOk).Max(Obeyed);

            CombatDeclarationRules.MaxAttackRequirements(eligible, alice, players, null, null).Should().Be(max, $"board {board}");
            foreach (var plan in plans)
            {
                var expected = RestrictionsOk(plan) && Obeyed(plan) == max;
                var reason = CombatDeclarationRules.ValidateAttacks(plan, eligible, alice, bob, players, null, null);
                (reason is null).Should().Be(expected, $"board {board}: {reason}");
                var repaired = CombatDeclarationRules.RepairAttacks(plan, eligible, alice, bob, players, null, null);
                CombatDeclarationRules.ValidateAttacks(repaired, eligible, alice, bob, players, null, null)
                    .Should().BeNull($"board {board}: the repair must be legal");
            }
        }
    }

    [Fact]
    public void Attacks_AttackTaxedCompanion_DoesNotMakeALoneMustAttackCreatureAttack()
    {
        // CR 508.1d — a requirement never obliges paying a cost: when the only
        // possible companion could attack only through a tax, the lone
        // must-attack creature that can't attack alone may stay home.
        var alice = new Player("Alice", 20);
        var bob = new Player("Bob", 20);
        var rng = new System.Random(1);
        var flunkies = Make(alice, "Flunkies", rng, Array.Empty<(string, int)>());
        flunkies.AddAbility(new KeywordAbility("AttacksEachCombat", flunkies, alice));
        flunkies.AddAbility(new KeywordAbility("CantAttackAlone", flunkies, alice));
        var bears = Make(alice, "Bears", rng, Array.Empty<(string, int)>());
        var registry = new AttackRestrictionRegistry();
        var tax = PayPerAttackerRestriction.FlatMana(bob, Majik.Core.ValueObjects.ManaCost.Parse("{2}"));
        registry.Register(tax);
        tax.MarkPaid(flunkies); // Flunkies may attack for free; Bears only through the tax.
        var eligible = new Permanent[] { flunkies, bears };
        var players = new[] { alice, bob };

        CombatDeclarationRules.MustAttack(eligible, alice, players, null, registry).Should().Equal(flunkies);
        CombatDeclarationRules.MaxAttackRequirements(eligible, alice, players, null, registry).Should().Be(0);
        CombatDeclarationRules.ValidateAttacks(CombatPlan.None, eligible, alice, bob, players, null, registry).Should().BeNull();
    }

    private static string Describe(BlockPlan p) =>
        p.Blockers.Count == 0 ? "(no blocks)" : string.Join(", ", p.Blockers.Select(d => $"{d.Blocker.Name}->{d.Attacker.Name}"));
}
