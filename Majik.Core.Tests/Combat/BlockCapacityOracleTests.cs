using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Simulation;
using Majik.Core.Zones;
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

    [Fact]
    public void RepairDropsTheLastChargeAndKeepsEveryPairCoveredByTheFirstToll()
    {
        using var game = new TestGame();
        var a = game.Place(game.Alice, new Creature("A", "{1}", 2, 2));
        var b = game.Place(game.Alice, new Creature("B", "{1}", 2, 2));
        var guard = game.Place(game.Bob, new Creature("Guard", "{1}", 2, 2));
        var helper = game.Place(game.Bob, new Creature("Helper", "{1}", 2, 2));
        game.Place(game.Bob, "Wastes");
        var effects = game.Services.Effects;
        effects.Register(RuleEffects.UnlimitedBlocksThisTurn(guard));
        var costs = game.Services.AttackRestrictions;
        costs.Register(BlockCost.PerBlocker(_ => 1));
        var request = new BlockRequest(game.Bob, [a, b], [guard, helper], effects, costs);
        var plan = new BlockPlan([new(guard, b), new(helper, b), new(guard, a)]);
        request.CostOf(plan)!.TotalValue.Should().Be(2);
        var repaired = request.Repair(plan);
        request.Check(repaired).Should().BeNull();
        repaired.Blockers.Should().Equal(plan.Blockers[0], plan.Blockers[2]);

        var extra = new BlockCost((_, target) => target == a ? 1 : 0);
        costs.Register(extra);
        request.CostOf(plan)!.TotalValue.Should().Be(3);
        request.Repair(plan).Blockers.Should().Equal(plan.Blockers[0]);
        costs.Unregister(extra);
        request.Check(repaired).Should().BeNull();
    }

    [Fact]
    public void AConditionalTollCanChangeWithoutReregisteringTheCost()
    {
        using var game = new TestGame();
        var a = game.Place(game.Alice, new Creature("A", "{1}", 2, 2));
        var guard = game.Place(game.Bob, new Creature("Guard", "{1}", 2, 2));
        var effects = game.Services.Effects;
        effects.Register(RuleEffects.BlockEachAttackerThisTurn(guard));
        var toll = 0;
        var costs = game.Services.AttackRestrictions;
        costs.Register(BlockCost.PerBlocker(_ => toll));
        var request = new BlockRequest(game.Bob, [a], [guard], effects, costs);
        var original = request.Default;
        original.Blockers.Should().ContainSingle();
        toll = 1;
        request.RequirementsToObey.Should().Be(0);
        request.Check(request.Default).Should().BeNull();
        request.Repair(original).Blockers.Should().BeEmpty();
        toll = 0;
        request.RequirementsToObey.Should().Be(1);
    }

    [Fact]
    public async Task EachAttackerRequirementFollowsOnlyItsOwnIncarnationInAFork()
    {
        using var game = new TestGame();
        var a = game.Place(game.Alice, new Creature("A", "{1}", 2, 2));
        var b = game.Place(game.Alice, new Creature("B", "{1}", 2, 2));
        var guard = game.Place(game.Bob, new Creature("Guard", "{1}", 2, 2));
        var effects = game.Services.Effects;
        effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, 1));
        effects.Register(RuleEffects.UnlimitedBlocksThisTurn(guard));
        effects.Register(RuleEffects.BlockEachAttackerThisTurn(guard));
        var parent = new BlockRequest(game.Bob, [a, b], [guard], effects);
        parent.Check(new BlockPlan([new(guard, a), new(guard, a)])).Should().Contain("more than once");
        var fork = GameStateCloner.Clone(game.Players);
        using (fork.Players[0].Game!.EnterScope())
        {
            var copy = (Permanent)fork.CardMap[guard.InstanceId];
            var child = new BlockRequest(fork.PlayerMap[game.Bob],
                [(Permanent)fork.CardMap[a.InstanceId], (Permanent)fork.CardMap[b.InstanceId]], [copy], fork.Effects);
            child.RequirementsToObey.Should().Be(2);
            child.Default.Blockers.Should().OnlyContain(pair => pair.Blocker == copy);
            fork.Effects!.ExpireEndOfTurn();
            child.RequirementsToObey.Should().Be(0);
        }
        parent.RequirementsToObey.Should().Be(2);
        game.Leave(guard, ZoneType.Exile);
        await game.Services.Zones.MoveCardAsync(guard, ZoneType.Exile, ZoneType.Battlefield,
            ResolutionContext.For(game.Bob, null, null, chosenTargets: null), game.Bob);
        new BlockRequest(game.Bob, [a, b], [guard], effects).RequirementsToObey.Should().Be(0);
    }

    [Theory]
    [InlineData(10, 10, 0, 3)]
    [InlineData(10, 10, 10, 3)]
    [InlineData(30, 30, 0)]
    [InlineData(100, 1, 0)]
    [InlineData(30, 30, 3)]
    [Trait("Category", "Benchmark")]
    public void MatchingWorkIsBoundedByLegalPairs(int attackerCount, int blockerCount, int menaceCount, int capacity = 1)
    {
        using var game = new TestGame();
        var attackers = Enumerable.Range(0, attackerCount)
            .Select(i => (Permanent)game.Place(game.Alice, new Creature($"A{i}", "{1}", 2, 2))).ToArray();
        var blockers = Enumerable.Range(0, blockerCount)
            .Select(i => (Permanent)game.Place(game.Bob, new Creature($"B{i}", "{1}", 2, 2))).ToArray();
        foreach (var a in attackers.Take(menaceCount == 0 || capacity > 1 ? attackerCount : 1))
            a.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", a, game.Alice));
        foreach (var a in attackers.Take(menaceCount))
            a.AddAbility(new KeywordAbility("Menace", a, game.Alice));
        var effects = game.Services.Effects;
        if (blockerCount == 1) effects.Register(RuleEffects.UnlimitedBlocksThisTurn(blockers[0]));
        if (capacity > 1)
            foreach (var blocker in blockers) effects.Register(RuleEffects.AdditionalBlocksThisTurn(blocker, capacity - 1));
        else if (menaceCount > 0)
        {
            effects.Register(RuleEffects.AdditionalBlocksThisTurn(blockers[0], 1));
            effects.Register(RuleEffects.BlockEachAttackerThisTurn(blockers[0]));
        }
        var work = new CombatDeclarationRules.BlockSearchWork();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var maximum = CombatDeclarationRules.CountedMaxBlockRequirements(attackers, blockers, work);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        maximum.Should().Be(blockerCount == 1 ? attackerCount : blockerCount * capacity + (menaceCount > 0 && capacity == 1 ? 2 : 0));
        var bound = 1 << Math.Min(menaceCount, 3);
        work.Matchings.Should().BeInRange(1, bound);
        work.Steps.Should().BeLessThan(1L * bound * attackerCount * blockerCount * (2 * blockerCount * capacity + 5));
        output.WriteLine($"{attackerCount} attackers, {blockerCount} blockers, {menaceCount} menace. " +
            $"Matchings {work.Matchings}, steps {work.Steps}, allocated bytes {bytes}");
    }

}
