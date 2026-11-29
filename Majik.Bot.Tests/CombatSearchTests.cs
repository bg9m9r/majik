using FluentAssertions;
using Majik.Bot.Combat;
using Majik.Bot.Evaluation;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Xunit;

namespace Majik.Bot.Tests;

public class CombatSearchTests
{
    [Fact]
    public void NoBlockers_AttackWithEverything()
    {
        var s = new BotTestScenario();
        var goblin = s.AddCreatureToBattlefield(s.Self, "Goblin", 2, 1);
        var bear   = s.AddCreatureToBattlefield(s.Self, "Bear", 2, 2);
        var policy = new CombatPolicy(ArchetypeWeights.Burn);
        var plan = policy.PickAttackers(s.Context, s.Self, new Creature[] { goblin, bear });
        plan.Attackers.Should().HaveCount(2);
    }

    [Fact]
    public void HardBlocker_DontAttackIntoTrade_AsBurn()
    {
        var s = new BotTestScenario();
        var small = s.AddCreatureToBattlefield(s.Self, "Goblin", 1, 1);
        s.AddCreatureToBattlefield(s.Opponent, "Big Blocker", 4, 4);
        var policy = new CombatPolicy(ArchetypeWeights.Burn);
        var plan = policy.PickAttackers(s.Context, s.Self, new Creature[] { small });
        plan.Attackers.Should().BeEmpty();
    }

    [Fact]
    public void ProfitableSwing_TakeIt()
    {
        var s = new BotTestScenario();
        var attacker = s.AddCreatureToBattlefield(s.Self, "Tarmogoyf", 3, 3);
        s.AddCreatureToBattlefield(s.Opponent, "Bear", 2, 2);
        var policy = new CombatPolicy(ArchetypeWeights.Prowess);
        var plan = policy.PickAttackers(s.Context, s.Self, new Creature[] { attacker });
        plan.Should().NotBeNull();
    }

    [Fact]
    public void AnExhaustedBudget_StillScoresEveryAttack_SoTheLethalSwingIsTaken()
    {
        // Issue 3602 — the shape of ScriptedBlockRemapTests: a lethal 4/4
        // into a 1/1 chump blocker, opponent at 3. With no budget left the
        // greedy pass used to stop before scoring any attack, so the bot
        // never attacked. A zero work budget skips only the exact pass.
        var s = new BotTestScenario(oppLife: 3);
        var brute = s.AddCreatureToBattlefield(s.Self, "Brute44", 4, 4);
        s.AddCreatureToBattlefield(s.Opponent, "Chump11", 1, 1);
        var expected = new CombatPolicy(ArchetypeWeights.Burn)
            .PickAttackers(s.Context, s.Self, new Creature[] { brute });

        for (var i = 0; i < 20; i++)
        {
            var plan = new CombatPolicy(ArchetypeWeights.Burn, workBudget: 0)
                .PickAttackers(s.Context, s.Self, new Creature[] { brute });
            plan.Attackers.Select(a => a.Attacker).Should().Equal(brute);
        }
        expected.Attackers.Select(a => a.Attacker).Should().Equal(brute);
    }

    /// <summary>#3849 — the attack search is bounded by work, not time: the
    /// exact pass runs exactly when its counted work fits the budget, so the
    /// same board gives the same plan however busy the machine is.</summary>
    [Theory]
    [InlineData(1, 1, 3)]
    [InlineData(2, 2, 18)]
    [InlineData(3, 3, 170)]
    [InlineData(4, 4, 2200)]
    public void DeepPassWork_CountsEveryBlockAssignment(int attackers, int blockers, long expected)
    {
        CombatSearch.DeepPassWork(attackers, blockers).Should().Be(expected);
        CombatSearch.DeepPassWork(4, 4).Should().BeLessThanOrEqualTo(CombatSearch.DefaultWorkBudget,
            "the default budget always completes the largest exact pass the caps allow");
    }

    [Fact]
    public void TheExactPass_RunsByWorkBudget_NotByTime()
    {
        // The trap board of IterativeDeepening_DeclinesAttack_...: only the
        // exact pass declines it, so the plan shows which pass ran.
        var s = new BotTestScenario();
        var a1 = s.AddCreatureToBattlefield(s.Self, "BigGuy", 4, 4);
        var a2 = s.AddCreatureToBattlefield(s.Self, "SmallGuy", 2, 2);
        s.AddCreatureToBattlefield(s.Opponent, "Bear", 2, 2);
        s.AddCreatureToBattlefield(s.Opponent, "Wall", 3, 3);
        var eligible = new Creature[] { a1, a2 };
        var work = (int)CombatSearch.DeepPassWork(2, 2);

        var exact = new CombatPolicy(ArchetypeWeights.Burn, workBudget: work).PickAttackers(s.Context, s.Self, eligible);
        var greedy = new CombatPolicy(ArchetypeWeights.Burn, workBudget: work - 1).PickAttackers(s.Context, s.Self, eligible);

        exact.Attackers.Select(a => a.Attacker).Should().NotContain(a1, "the exact pass sees the trade into the 4/4");
        greedy.Attackers.Select(a => a.Attacker).Should().Contain(a1, "without the exact pass the greedy projection attacks");
        for (var i = 0; i < 20; i++)
            new CombatPolicy(ArchetypeWeights.Burn, workBudget: work).PickAttackers(s.Context, s.Self, eligible)
                .Attackers.Select(a => a.Attacker).Should().Equal(exact.Attackers.Select(a => a.Attacker));
    }

    [Fact]
    public void Budget_Honored_LargeBoard()
    {
        var s = new BotTestScenario();
        var attackers = new List<Creature>();
        for (var i = 0; i < 12; i++)
            attackers.Add(s.AddCreatureToBattlefield(s.Self, $"C{i}", 2, 2));
        var policy = new CombatPolicy(ArchetypeWeights.Prowess);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plan = policy.PickAttackers(s.Context, s.Self, attackers);
        sw.Stop();
        plan.Should().NotBeNull();
        sw.ElapsedMilliseconds.Should().BeLessThan(500);
    }

    /// <summary>
    /// Greedy block projection picks the wrong blockers, making a bad
    /// attack look profitable. With small boards the deeper pass enumerates
    /// every opponent block assignment (pessimistic for bot), exposing the
    /// trap. Bot A1=4/4 + A2=2/2 vs opp B1=2/2 + B2=3/3:
    ///   Greedy: A1 unblocked (+4 dmg), A2 hard-blocked by B2 → +4 score.
    ///   Optimal opp: trade B2 into A1 (kill 4/4 for 3/3), unblock A2 → bot
    ///   loses its best creature for a small one. Negative score.
    /// The 2-ply minimax must decline this attack.
    /// </summary>
    [Fact]
    public void IterativeDeepening_DeclinesAttack_WhenOptimalOppBlockMakesItBad()
    {
        var s = new BotTestScenario();
        var a1 = s.AddCreatureToBattlefield(s.Self, "BigGuy", 4, 4);
        var a2 = s.AddCreatureToBattlefield(s.Self, "SmallGuy", 2, 2);
        s.AddCreatureToBattlefield(s.Opponent, "Bear", 2, 2);
        s.AddCreatureToBattlefield(s.Opponent, "Hill Giant", 3, 3);
        var policy = new CombatPolicy(ArchetypeWeights.Prowess);

        var plan = policy.PickAttackers(s.Context, s.Self, new Creature[] { a1, a2 });

        // Should NOT attack with the 4/4 — opp would trade it for a 3/3.
        plan.Attackers.Select(a => a.Attacker).Should().NotContain(a1);
    }

    /// <summary>
    /// Sanity: deepening must not regress no-blocker cases — full swing
    /// remains correct.
    /// </summary>
    [Fact]
    public void IterativeDeepening_StillSwingsWide_WhenNoBlockers()
    {
        var s = new BotTestScenario();
        var a1 = s.AddCreatureToBattlefield(s.Self, "Goblin", 2, 1);
        var a2 = s.AddCreatureToBattlefield(s.Self, "Bear",   2, 2);
        var a3 = s.AddCreatureToBattlefield(s.Self, "Knight", 3, 3);
        var policy = new CombatPolicy(ArchetypeWeights.Burn);

        var plan = policy.PickAttackers(s.Context, s.Self, new Creature[] { a1, a2, a3 });

        plan.Attackers.Should().HaveCount(3);
    }

    /// <summary>
    /// CR 509.1b — tapped creatures can't block. The attack model must not
    /// count them as defense. Mirror of HardBlocker_DontAttackIntoTrade_AsBurn:
    /// same board, but the 4/4 is tapped, so the 1/1 should swing freely.
    /// </summary>
    [Fact]
    public void TappedBlocker_DoesNotDeterAttack()
    {
        var s = new BotTestScenario();
        var small = s.AddCreatureToBattlefield(s.Self, "Goblin", 1, 1);
        var big = s.AddCreatureToBattlefield(s.Opponent, "Big Blocker", 4, 4);
        big.Tap();
        var policy = new CombatPolicy(ArchetypeWeights.Burn);
        var plan = policy.PickAttackers(s.Context, s.Self, new Creature[] { small });
        plan.Attackers.Should().HaveCount(1);
    }

    /// <summary>
    /// CR 509.1b — a ground creature can't block a flyer. The attack model
    /// must treat the flying 1/1 as unblockable here and attack.
    /// </summary>
    [Fact]
    public void FlyingAttacker_NotDeterredByGroundBlocker()
    {
        var s = new BotTestScenario();
        var flyer = s.AddCreatureToBattlefield(s.Self, "Bird", 1, 1);
        flyer.AddAbility(new KeywordAbility("Flying"));
        s.AddCreatureToBattlefield(s.Opponent, "Big Blocker", 4, 4);
        var policy = new CombatPolicy(ArchetypeWeights.Burn);
        var plan = policy.PickAttackers(s.Context, s.Self, new Creature[] { flyer });
        plan.Attackers.Should().HaveCount(1);
    }
}
