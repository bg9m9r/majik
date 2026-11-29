using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #3674 — the rules every declared attack and block is checked against
/// (CR 508.1, 509.1), and the heuristic bot's declarations passing them.
/// </summary>
public class CombatDeclarationRulesTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly ContinuousEffectsService _effects = new();

    private Creature On(Player p, Creature c, params string[] keywords)
    {
        c.SetOwner(p);
        c.SetController(p);
        c.SetZone(ZoneType.Battlefield);
        c.ClearSummoningSickness();
        foreach (var k in keywords) c.AddAbility(new Majik.Core.Abilities.KeywordAbility(k, c, p));
        p.Zones.Battlefield.AddCard(c);
        return c;
    }

    private static BlockPlan Blocks(params (Permanent Blocker, Permanent Attacker)[] pairs) =>
        new(pairs.Select(p => new Majik.Core.Players.Agents.BlockerDeclaration(p.Blocker, p.Attacker)).ToList());

    private CombatPlan Attacks(params Permanent[] attackers) =>
        new(attackers.Select(a => new Majik.Core.Players.Agents.AttackerDeclaration(a, _bob)).ToList());

    [Fact]
    public void AGroundCreature_CannotBlockAFlier_AReachCreatureCan()
    {
        var angel = On(_alice, new Creature("Serra Angel", "{3}{W}{W}", 4, 4), "Flying");
        var bears = On(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var spider = On(_bob, new Creature("Giant Spider", "{3}{G}", 2, 4), "Reach");

        CombatDeclarationRules.ValidateBlocks(Blocks((bears, angel)), new[] { angel }, new Permanent[] { bears, spider }, null)
            .Should().NotBeNull().And.Contain("flying");
        CombatDeclarationRules.ValidateBlocks(Blocks((spider, angel)), new[] { angel }, new Permanent[] { bears, spider }, null)
            .Should().BeNull();
        CombatDeclarationRules.LegalBlocks(new[] { angel }, new Permanent[] { bears, spider }, null)
            .Keys.Should().Equal(spider);
    }

    [Fact]
    public void AMenaceCreature_NeedsTwoBlockers()
    {
        var neonate = On(_alice, new Creature("Insolent Neonate", "{R}", 1, 1), "Menace");
        var a = On(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var b = On(_bob, new Creature("Savannah Lions", "{W}", 2, 1));

        CombatDeclarationRules.MinBlockers(neonate).Should().Be(2);
        CombatDeclarationRules.ValidateBlocks(Blocks((a, neonate)), new[] { neonate }, new Permanent[] { a, b }, null)
            .Should().Contain("2 or more");
        CombatDeclarationRules.ValidateBlocks(Blocks((a, neonate), (b, neonate)), new[] { neonate }, new Permanent[] { a, b }, null)
            .Should().BeNull();
    }

    [Fact]
    public void AMustAttackCreature_LeftHome_IsIllegal()
    {
        var juggernaut = On(_alice, new Creature("Juggernaut", "{4}", 5, 3), "AttacksEachCombat");

        var reason = CombatDeclarationRules.ValidateAttacks(CombatPlan.None, new Permanent[] { juggernaut },
            _alice, _bob, new[] { _alice, _bob }, null, null);
        reason.Should().NotBeNull().And.Contain("Juggernaut");
        CombatDeclarationRules.ValidateAttacks(Attacks(juggernaut), new Permanent[] { juggernaut },
            _alice, _bob, new[] { _alice, _bob }, null, null).Should().BeNull();
    }

    [Fact]
    public void ACantAttackAloneCreature_NeedsACompanion()
    {
        var flunkies = MoggFlunkiesFactory.Create(_alice);
        On(_alice, flunkies);
        var bears = On(_alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var eligible = new Permanent[] { flunkies, bears };

        CombatDeclarationRules.ValidateAttacks(Attacks(flunkies), eligible, _alice, _bob, new[] { _alice, _bob }, null, null)
            .Should().Contain("alone");
        CombatDeclarationRules.ValidateAttacks(Attacks(flunkies, bears), eligible, _alice, _bob, new[] { _alice, _bob }, null, null)
            .Should().BeNull();
    }

    [Fact]
    public async Task TheHeuristicBot_DoesNotBlockAFlierWithAGroundCreature()
    {
        var angel = On(_alice, new Creature("Serra Angel", "{3}{W}{W}", 4, 4), "Flying");
        var bears = On(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var ctx = new GameContext(_bob, new[] { _alice, _bob }, _alice, 3, StepStateType.DeclareBlockers,
            new Majik.Core.Stack.Stack(new EventBus()));

        var plan = await new HeuristicBotAgent().DeclareBlockersAsync(ctx, new Permanent[] { angel }, new Permanent[] { bears });

        CombatDeclarationRules.ValidateBlocks(plan, new Permanent[] { angel }, new Permanent[] { bears }, null).Should().BeNull();
        plan.Blockers.Should().BeEmpty();
    }
}
