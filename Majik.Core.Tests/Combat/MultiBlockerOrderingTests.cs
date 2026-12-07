using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4125 — CR 510.1c, 702.19b through <see cref="CombatFlow"/>: there is no
/// damage assignment order. A creature blocked by two or more creatures
/// divides its damage as the attacking player chooses; trample reaches the
/// player only once every blocker has lethal (deathtouch: 1). Without an
/// answer (and for the bot) the default is lethal to each blocker in the
/// order declared, the rest to the last, or with trample to the player. An
/// illegal answer is replaced by the default.
/// </summary>
public class MultiBlockerOrderingTests
{
    private readonly EventBus _bus = new();
    private readonly ZoneService _zones;
    private readonly StateBasedActions _sba;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly ScriptedAgent _atk = new();

    public MultiBlockerOrderingTests()
    {
        _zones = new ZoneService(_bus);
        _sba = new StateBasedActions(_bus, _zones);
    }

    [Fact]
    public async Task FourPower_VsTwoTwoBlockers_Default_KillsBoth()
    {
        var attacker = Make("Attacker", 4, 4, _alice);
        var b1 = Make("Blocker1", 2, 2, _bob);
        var b2 = Make("Blocker2", 2, 2, _bob);

        await RunCombat(attacker, new[] { b1, b2 });

        _atk.CombatDamageAsked.Should().ContainSingle("two blockers: the attacking player chooses");
        b1.Zone.Should().Be(ZoneType.Graveyard);
        b2.Zone.Should().Be(ZoneType.Graveyard);
        attacker.Zone.Should().Be(ZoneType.Graveyard); // took 2+2 damage back
    }

    [Fact]
    public async Task ThreePower_VsTwoTwoBlockers_Default_KillsFirst_TheRestToTheSecond()
    {
        var attacker = Make("Attacker", 3, 5, _alice);
        var b1 = Make("Blocker1", 2, 2, _bob);
        var b2 = Make("Blocker2", 2, 2, _bob);

        await RunCombat(attacker, new[] { b1, b2 });

        b1.Zone.Should().Be(ZoneType.Graveyard); // 2 dmg, lethal
        b2.Zone.Should().Be(ZoneType.Battlefield); // 1 dmg, survives
        b2.Damage.Should().Be(1);
        attacker.Zone.Should().Be(ZoneType.Battlefield); // 2+2=4 toughness, survives
    }

    /// <summary>No order: the attacking player may put all 3 on the second
    /// blocker and none on the first (CR 510.1c).</summary>
    [Fact]
    public async Task ThreePower_VsTwoTwoBlockers_TheAttackerChooses_AllOnTheSecond()
    {
        var attacker = Make("Attacker", 3, 5, _alice);
        var b1 = Make("Blocker1", 2, 2, _bob);
        var b2 = Make("Blocker2", 2, 2, _bob);
        _atk.QueueCombatDamage(0, 3);

        await RunCombat(attacker, new[] { b1, b2 });

        b1.Zone.Should().Be(ZoneType.Battlefield);
        b1.Damage.Should().Be(0);
        b2.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ThreePowerWithTrample_VsOneBlocker_Default_OverflowsToPlayer()
    {
        var attacker = Make("Tramp", 3, 3, _alice, "Trample");
        var blocker = Make("Bear", 2, 2, _bob);

        await RunCombat(attacker, new[] { blocker });

        blocker.Zone.Should().Be(ZoneType.Graveyard);
        _bob.LifeTotal.Should().Be(19); // 1 overflow
    }

    /// <summary>Trample may keep more than lethal on the blocker (CR
    /// 702.19b): 3 on the Bear, none to Bob.</summary>
    [Fact]
    public async Task Trample_TheAttackerMayKeepAllOnTheBlocker()
    {
        var attacker = Make("Tramp", 3, 3, _alice, "Trample");
        var blocker = Make("Bear", 2, 2, _bob);
        _atk.QueueCombatDamage(3, 0);

        await RunCombat(attacker, new[] { blocker });

        blocker.AsItLeft()!.MarkedDamage.Should().Be(3);
        _bob.LifeTotal.Should().Be(20);
    }

    /// <summary>Trample past a blocker without lethal is illegal (CR
    /// 702.19b, 510.1e): the default (2 to the Bear, 1 to Bob) is dealt.</summary>
    [Fact]
    public async Task Trample_PastLethal_IsIllegal_TheDefaultIsDealt()
    {
        var attacker = Make("Tramp", 3, 3, _alice, "Trample");
        var blocker = Make("Bear", 2, 2, _bob);
        _atk.QueueCombatDamage(1, 2);

        await RunCombat(attacker, new[] { blocker });

        blocker.Zone.Should().Be(ZoneType.Graveyard);
        _bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task DeathtouchTwoPower_VsTwoBigBlockers_Default_KillsBoth()
    {
        var attacker = Make("Snake", 2, 1, _alice, "Deathtouch");
        var b1 = Make("Giant1", 5, 5, _bob);
        var b2 = Make("Giant2", 5, 5, _bob);

        await RunCombat(attacker, new[] { b1, b2 });

        b1.Zone.Should().Be(ZoneType.Graveyard); // deathtouch 1 dmg
        b2.Zone.Should().Be(ZoneType.Graveyard); // deathtouch 1 dmg
        attacker.Zone.Should().Be(ZoneType.Graveyard); // 5 dmg back from b1 alone
    }

    private async Task RunCombat(Creature attacker, IReadOnlyList<Creature> blockers)
    {
        attacker.SetZone(ZoneType.Battlefield);
        attacker.HasSummoningSickness = false;
        _alice.Zones.Battlefield.AddCard(attacker);
        foreach (var b in blockers)
        {
            b.SetZone(ZoneType.Battlefield);
            _bob.Zones.Battlefield.AddCard(b);
        }

        var flow = new CombatFlow(_bus, _sba);
        var atk = _atk;
        atk.QueueAttackers(new CombatPlan(new[]
        {
            new Majik.Core.Players.Agents.AttackerDeclaration(attacker, _bob),
        }));
        var blk = new ScriptedAgent();
        blk.QueueBlockers(new BlockPlan(
            blockers.Select(b => new Majik.Core.Players.Agents.BlockerDeclaration(b, attacker)).ToList()));

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, new Majik.Core.Stack.Stack());

        await flow.RunCombatAsync(_alice, _bob, atk, blk,
            new[] { attacker }, ctx);
    }

    private static Creature Make(string name, int p, int t, Player owner, params string[] keywords)
    {
        var c = new Creature(name, "1", p, t) { Owner = owner, Controller = owner };
        foreach (var kw in keywords)
        {
            c.AddAbility(new KeywordAbility(kw, c, owner));
        }
        return c;
    }
}
