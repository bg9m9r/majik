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
using Majik.TestSupport;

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
    private readonly TestGame _game = new();
    private const int Boards = 400;

    private static Creature Make(TestGame game, Player p, string name, System.Random rng, (string Keyword, int Percent)[] options)
    {
        var c = new Creature(name, "{1}", 2, 2);
        c.SetOwner(p);
        c.SetController(p);
        c.ClearSummoningSickness();
        foreach (var (k, pct) in options)
        {
            if (rng.Next(100) >= pct) continue;
            c.AddAbility(k == "CantBeBlockedExceptByMinBlockers"
                ? new KeywordAbility(k, c, p, arg: 3)
                : new KeywordAbility(k, c, p));
        }
        game.Place(p, c);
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
            using var game = new TestGame();
            var alice = game.Alice;
            var bob = game.Bob;
            var attackers = Enumerable.Range(0, rng.Next(1, 4))
                .Select(i => (Permanent)Make(game, alice, $"A{i}", rng, AttackerKeywords)).ToList();
            var blockers = Enumerable.Range(0, rng.Next(1, 6))
                .Select(i => (Permanent)Make(game, bob, $"B{i}", rng, BlockerKeywords)).ToList();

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

    /// <summary>#3727 — larger boards (up to 4 attackers and 6 blockers):
    /// the maximum still equals the brute force, and the repair of random
    /// declarations is legal.</summary>
    [Fact]
    public void Blocks_OnLargerBoards_TheMaximumMatchesTheBruteForce_AndRepairsAreLegal()
    {
        var rng = new System.Random(3727);
        for (var board = 0; board < 40; board++)
        {
            using var game = new TestGame();
            var alice = game.Alice;
            var bob = game.Bob;
            var attackers = Enumerable.Range(0, rng.Next(3, 5))
                .Select(i => (Permanent)Make(game, alice, $"A{i}", rng, AttackerKeywords)).ToList();
            var blockers = Enumerable.Range(0, rng.Next(4, 7))
                .Select(i => (Permanent)Make(game, bob, $"B{i}", rng, BlockerKeywords)).ToList();

            var plans = AllBlockPlans(attackers, blockers).ToList();
            var max = plans.Where(p => BruteRestrictionsOk(p, attackers)).Max(BruteObeyed);
            CombatDeclarationRules.MaxBlockRequirements(attackers, blockers, null)
                .Should().Be(max, $"board {board}");
            for (var k = 0; k < 20; k++)
            {
                var plan = plans[rng.Next(plans.Count)];
                var repaired = CombatDeclarationRules.RepairBlocks(plan, attackers, blockers, null);
                CombatDeclarationRules.ValidateBlocks(repaired, attackers, blockers, null)
                    .Should().BeNull($"board {board}: the repair of {Describe(plan)} is {Describe(repaired)}");
            }
        }
    }

    private (List<Permanent> Attackers, List<Permanent> Blockers) ManyLures(int lures, int menaceLures, int blockers)
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var none = Array.Empty<(string, int)>();
        var attackers = new List<Permanent>();
        for (var i = 0; i < lures; i++)
        {
            var a = Make(_game, alice, $"A{i}", new System.Random(i), none);
            a.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", a, alice));
            if (i < menaceLures) a.AddAbility(new KeywordAbility("Menace", a, alice));
            attackers.Add(a);
        }
        var bs = Enumerable.Range(0, blockers).Select(i => (Permanent)Make(_game, bob, $"B{i}", new System.Random(i), none)).ToList();
        return (attackers, bs);
    }

    /// <summary>#3794 — the same board, and one where all 20 need two blockers:
    /// the search for the maximum stays polynomial. Counted in work, not time:
    /// a search of every subset of the attackers matches over a million sets.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(20)]
    public void Blocks_TwentyLureAttackers_TheSearchStaysPolynomial(int menaceLures)
    {
        const int Lures = 20, Blockers = 20;
        var (attackers, blockers) = ManyLures(Lures, menaceLures, Blockers);
        var work = new CombatDeclarationRules.BlockSearchWork();

        CombatDeclarationRules.CountedMaxBlockRequirements(attackers, blockers, work).Should().Be(Blockers);

        work.Matchings.Should().BeInRange(1, Lures * Lures, "the sets of attackers tried grow with their square at most");
        work.Steps.Should().BeInRange(1, Lures * Lures * Blockers * Blockers, "each matching is itself polynomial");
    }

    /// <summary>#3727 — 20 Lure-style attackers against 20 blockers: every
    /// blocker must block. The maximum, the check and the repair together are
    /// polynomial (the subset search took over a minute); their time is held
    /// only as a benchmark (#3794).</summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public void Blocks_TwentyLureAttackersAgainstTwentyBlockers_EveryBlockerBlocks()
    {
        var (attackers, blockers) = ManyLures(20, menaceLures: 3, blockers: 20);
        var none = new BlockPlan(Array.Empty<BlockerDeclaration>());
        Majik.TestSupport.Benchmark.Within(TimeSpan.FromMilliseconds(500), () =>
        {
            var max = CombatDeclarationRules.MaxBlockRequirements(attackers, blockers, null);
            var reason = CombatDeclarationRules.ValidateBlocks(none, attackers, blockers, null);
            var repaired = CombatDeclarationRules.RepairBlocks(none, attackers, blockers, null);
            max.Should().Be(20, "each of the 20 blockers can block a Lure-style attacker");
            reason.Should().NotBeNull("blocking nothing obeys none of the 20 requirements");
            CombatDeclarationRules.ValidateBlocks(repaired, attackers, blockers, null).Should().BeNull();
        });
    }

    /// <summary>#3727 — more than 20 Lure-style attackers: none is ignored.
    /// 25 attackers and 25 blockers, where only the last attacker can be
    /// blocked by the last 5 blockers (the rest fly): all 25 must block.</summary>
    [Fact]
    public void Blocks_MoreThanTwentyLureAttackers_NoneIsIgnored()
    {
        var (attackers, blockers) = ManyLures(25, menaceLures: 0, blockers: 25);
        for (var i = 0; i < 24; i++)
            attackers[i].AddAbility(new KeywordAbility("Flying", attackers[i], attackers[i].Controller!));
        for (var i = 0; i < 20; i++)
            blockers[i].AddAbility(new KeywordAbility("Reach", blockers[i], blockers[i].Controller!));
        CombatDeclarationRules.MaxBlockRequirements(attackers, blockers, null)
            .Should().Be(25, "the 20 with reach block fliers, the 5 without block the 25th attacker");
        var repaired = CombatDeclarationRules.RepairBlocks(new BlockPlan(Array.Empty<BlockerDeclaration>()), attackers, blockers, null);
        repaired.Blockers.Should().HaveCount(25);
        CombatDeclarationRules.ValidateBlocks(repaired, attackers, blockers, null).Should().BeNull();
    }

    /// <summary>#3709 — the minimum number of blockers is read through the
    /// layer system: a creature that loses all abilities has none (CR 613.1f).</summary>
    [Fact]
    public void MinBlockers_OfACreatureThatLostItsAbilities_IsOne()
    {
        var alice = _game.Alice;
        var svc = _game.Services.Effects;
        var troll = _game.Place(alice, new Creature("Troll", "{5}{B}{B}", 6, 5) { Owner = alice, Controller = alice, ActiveEffects = svc });
        troll.AddAbility(new KeywordAbility("CantBeBlockedExceptByMinBlockers", troll, alice, arg: 3));
        CombatDeclarationRules.MinBlockers(troll).Should().Be(3);

        svc.Register(Majik.Core.Effects.AbilityEffects.LoseAll(troll));
        CombatDeclarationRules.MinBlockers(troll).Should().Be(1, "it lost \"can't be blocked except by three or more creatures\"");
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
            using var game = new TestGame();
            var alice = game.Alice;
            var bob = game.Bob;
            var players = new[] { alice, bob };
            var eligible = Enumerable.Range(0, rng.Next(1, 6))
                .Select(i => (Permanent)Make(game, alice, $"C{i}", rng, AttackKeywords)).ToList();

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
                var reason = CombatDeclarationRules.ValidateAttacks(plan, eligible, alice, players, null, null);
                (reason is null).Should().Be(expected, $"board {board}: {reason}");
                var repaired = CombatDeclarationRules.RepairAttacks(plan, eligible, alice, players, null, null);
                CombatDeclarationRules.ValidateAttacks(repaired, eligible, alice, players, null, null)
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
        var alice = _game.Alice;
        var bob = _game.Bob;
        var rng = new System.Random(1);
        var flunkies = Make(_game, alice, "Flunkies", rng, Array.Empty<(string, int)>());
        flunkies.AddAbility(new KeywordAbility("AttacksEachCombat", flunkies, alice));
        flunkies.AddAbility(new KeywordAbility("CantAttackAlone", flunkies, alice));
        var bears = Make(_game, alice, "Bears", rng, Array.Empty<(string, int)>());
        var registry = new AttackRestrictionRegistry();
        registry.Register(new TaxOn(bears)); // Flunkies may attack for free; Bears only through the tax.
        var eligible = new Permanent[] { flunkies, bears };
        var players = new[] { alice, bob };

        CombatDeclarationRules.MustAttack(eligible, alice, players, null, registry).Should().Equal(flunkies);
        CombatDeclarationRules.MaxAttackRequirements(eligible, alice, players, null, registry).Should().Be(0);
        CombatDeclarationRules.ValidateAttacks(CombatPlan.None, eligible, alice, players, null, registry).Should().BeNull();
    }

    private sealed class TaxOn(Permanent taxed) : AttackRestriction
    {
        public override bool Protects(object defender) => true;
        public override int CostToAttack(Permanent attacker, object defender) => ReferenceEquals(attacker, taxed) ? 2 : 0;
    }

    private static string Describe(BlockPlan p) =>
        p.Blockers.Count == 0 ? "(no blocks)" : string.Join(", ", p.Blockers.Select(d => $"{d.Blocker.Name}->{d.Attacker.Name}"));
}
