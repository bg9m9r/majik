using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Combat;

public sealed class BlockCapacityOracleTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1, false, false, false)]
    [InlineData(2, true, false, false)]
    [InlineData(2, true, true, true)]
    [InlineData(null, true, true, false)]
    [InlineData(null, false, true, true)]
    public void JudgeAndRepairMatchIndependentPairEnumeration(int? capacity, bool menace, bool alone, bool tax)
    {
        using var game = new TestGame();
        var attackers = Enumerable.Range(0, 3).Select(i => (Permanent)game.Place(game.Alice, new Creature($"A{i}", "{1}", 2, 2))).ToArray();
        var blockers = Enumerable.Range(0, 2).Select(i => (Permanent)game.Place(game.Bob, new Creature($"B{i}", "{1}", 2, 2))).ToArray();
        for (var i = 0; i < 3; i++) game.Place(game.Bob, "Wastes");
        var (lure, menaceAttacker) = (attackers[0], attackers[1]);
        var (guard, helper) = (blockers[0], blockers[1]);
        lure.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", lure, game.Alice));
        if (menace) menaceAttacker.AddAbility(new KeywordAbility("Menace", menaceAttacker, game.Alice));
        if (alone) guard.AddAbility(new KeywordAbility("CantBlockAlone", guard, game.Bob));
        var effects = game.Services.Effects;
        if (capacity is > 1) effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, capacity.Value - 1));
        if (capacity is null) effects.Register(RuleEffects.UnlimitedBlocksThisTurn(guard));
        effects.Register(RuleEffects.BlockEachAttackerThisTurn(guard));
        var costs = game.Services.AttackRestrictions;
        if (tax) costs.Register(new BlockCost((b, a) => Taxed(new BlockerDeclaration(b, a)) ? 1 : 0));
        var request = new BlockRequest(game.Bob, attackers, blockers, effects, costs);
        var pairs = blockers.SelectMany(b => attackers.Select(a => new BlockerDeclaration(b, a))).ToArray();
        var plans = Enumerable.Range(0, 1 << pairs.Length)
            .Select(mask => new BlockPlan(pairs.Where((_, bit) => (mask & (1 << bit)) != 0).ToArray())).ToArray();
        var max = plans.Where(p => RespectsRestrictions(p) && !p.Blockers.Any(Taxed)).Max(Obeys);
        request.RequirementsToObey.Should().Be(max);
        request.Check(request.Default).Should().BeNull();
        foreach (var plan in plans)
        {
            var legal = RespectsRestrictions(plan) && Obeys(plan) >= max;
            (request.Check(plan) is null).Should().Be(legal);
            var repaired = request.Repair(plan);
            RespectsRestrictions(repaired).Should().BeTrue();
            Obeys(repaired).Should().BeGreaterThanOrEqualTo(max);
            request.Check(repaired).Should().BeNull();
            if (legal) repaired.Blockers.Should().Equal(plan.Blockers);
        }

        bool Taxed(BlockerDeclaration d) => tax && ReferenceEquals(d.Blocker, helper) && ReferenceEquals(d.Attacker, menaceAttacker);
        int Obeys(BlockPlan p) => p.Blockers.Sum(d => (ReferenceEquals(d.Blocker, guard) ? 1 : 0) + (ReferenceEquals(d.Attacker, lure) ? 1 : 0));
        bool RespectsRestrictions(BlockPlan p)
        {
            var guards = p.Blockers.Count(d => ReferenceEquals(d.Blocker, guard));
            var helpers = p.Blockers.Count(d => ReferenceEquals(d.Blocker, helper));
            return guards <= (capacity ?? 3) && helpers <= 1 && (!alone || guards == 0 || helpers > 0)
                && (!menace || p.Blockers.Count(d => ReferenceEquals(d.Attacker, menaceAttacker)) != 1);
        }
    }

    [Theory]
    [InlineData(30, 30, 0)]
    [InlineData(100, 1, 0)]
    [InlineData(30, 30, 3)]
    [Trait("Category", "Benchmark")]
    public void MatchingWorkIsBoundedByLegalPairs(int attackerCount, int blockerCount, int menaceCount)
    {
        using var game = new TestGame();
        var attackers = Enumerable.Range(0, attackerCount)
            .Select(i => (Permanent)game.Place(game.Alice, new Creature($"A{i}", "{1}", 2, 2))).ToArray();
        var blockers = Enumerable.Range(0, blockerCount)
            .Select(i => (Permanent)game.Place(game.Bob, new Creature($"B{i}", "{1}", 2, 2))).ToArray();
        foreach (var a in attackers.Take(menaceCount == 0 ? attackerCount : 1))
            a.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", a, game.Alice));
        foreach (var a in attackers.Take(menaceCount))
            a.AddAbility(new KeywordAbility("Menace", a, game.Alice));
        var effects = game.Services.Effects;
        if (blockerCount == 1) effects.Register(RuleEffects.UnlimitedBlocksThisTurn(blockers[0]));
        if (menaceCount > 0)
        {
            effects.Register(RuleEffects.AdditionalBlocksThisTurn(blockers[0], 1));
            effects.Register(RuleEffects.BlockEachAttackerThisTurn(blockers[0]));
        }
        var work = new CombatDeclarationRules.BlockSearchWork();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var maximum = CombatDeclarationRules.CountedMaxBlockRequirements(attackers, blockers, work);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        maximum.Should().Be(blockerCount == 1 ? attackerCount : blockerCount + (menaceCount > 0 ? 2 : 0));
        work.Matchings.Should().BeInRange(1, 1 << menaceCount);
        work.Steps.Should().BeLessThan(1L * (1 << menaceCount) * attackerCount * blockerCount * (2 * blockerCount + 5));
        output.WriteLine($"{attackerCount} attackers, {blockerCount} blockers, {menaceCount} menace. " +
            $"Matchings {work.Matchings}, steps {work.Steps}, allocated bytes {bytes}");
    }

}
