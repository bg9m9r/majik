using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Primitives;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #4403 — CR 608.2b / 115.1: the resolution recheck of a target request read
/// from its description uses the pool the target was chosen from. One target
/// that became illegal is ignored; the spell still acts on its legal ones, and
/// is countered only when every target is illegal.
/// </summary>
public class TextReadRiderResolutionRecheckTests
{
    private readonly EventBus _bus = new();
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly SpellCastFlow _flow;
    private readonly StackResolver _resolver;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    public TextReadRiderResolutionRecheckTests()
    {
        _stack = new Majik.Core.Stack.Stack(_bus);
        var zones = new ZoneService(_bus);
        _flow = new SpellCastFlow(_stack, zones, _bus);
        _resolver = new StackResolver(_bus, zones);
    }

    private GameContext Ctx() =>
        new(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    private Creature Creature(Player controller, string name, int power, int toughness)
    {
        var c = new Creature(name, "1", power, toughness) { Owner = controller, Controller = controller, Zone = ZoneType.Battlefield };
        controller.Zones.Battlefield.AddCard(c);
        return c;
    }

    /// <summary>A two-target test spell: "Choose target tapped creature and
    /// target creature with power 2 or less. Record each." Both requests ship
    /// no pool and no gatherer: their pools are read from the descriptions.</summary>
    private static SpellDefinition TwoTargetSpell(List<object> actedOn) => new(
        Modes: Array.Empty<string>(),
        HasVariableX: false,
        TargetRequests: new[]
        {
            new TargetRequest("target tapped creature", 1, 1, Array.Empty<object>()),
            new TargetRequest("target creature with power 2 or less", 1, 1, Array.Empty<object>()),
        },
        EffectFactory: p => new IEffect[]
        {
            Fx.Inline("record the targets", () =>
            {
                foreach (var slot in p.Targets)
                    foreach (var t in slot)
                        if (t is Permanent) actedOn.Add(t);
            }),
        });

    private async Task<Majik.Core.Spells.Spell> CastAsync(SpellDefinition def, params object[] targets)
    {
        var card = new Sorcery("Test Spell", "") { Owner = _alice, Controller = _alice };
        card.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(card);
        var agent = new ScriptedAgent();
        foreach (var t in targets) agent.QueueTargets(new[] { t });
        agent.QueueMana(ManaPayment.Empty);
        await _flow.CastAsync(_alice, card, def, agent, Ctx(), alternativeCost: null);
        return _stack.GetAll().OfType<Majik.Core.Spells.Spell>().Single();
    }

    [Fact]
    public async Task OneTargetUntaps_ItIsIgnored_AndTheOtherTargetIsStillActedOn()
    {
        var tapped = Creature(_bob, "Tapped Bear", 2, 2);
        tapped.Tap();
        var small = Creature(_bob, "Small One", 1, 1);
        var actedOn = new List<object>();
        var spell = await CastAsync(TwoTargetSpell(actedOn), tapped, small);

        tapped.Untap();
        await _resolver.ResolveTopAsync(_stack, game: Ctx());

        spell.IsTargetLegal(0, Ctx()).Should().BeFalse("CR 608.2b: no longer a tapped creature");
        spell.IsTargetLegal(1, Ctx()).Should().BeTrue();
        actedOn.Should().ContainSingle().Which.Should().BeSameAs(small,
            "CR 608.2b: the spell does nothing to the illegal target and still acts on the legal one");
    }

    [Fact]
    public async Task EveryTargetFailsItsRider_TheSpellIsCountered()
    {
        var tapped = Creature(_bob, "Tapped Bear", 2, 2);
        tapped.Tap();
        var small = Creature(_bob, "Small One", 1, 1);
        var actedOn = new List<object>();
        await CastAsync(TwoTargetSpell(actedOn), tapped, small);

        tapped.Untap();
        small.BasePower = 3;
        await _resolver.ResolveTopAsync(_stack, game: Ctx());

        actedOn.Should().BeEmpty("CR 608.2b: every target is illegal, so the spell doesn't resolve");
    }

    [Fact]
    public async Task ControllerRider_IsJudgedForTheSpellsController()
    {
        var mine = Creature(_alice, "Mine", 1, 1);
        var actedOn = new List<object>();
        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[] { new TargetRequest("target creature you control", 1, 1, Array.Empty<object>()) },
            EffectFactory: p => new IEffect[] { Fx.Inline("record", () => actedOn.AddRange(p.Targets.SelectMany(s => s).OfType<Permanent>())) });
        var spell = await CastAsync(def, mine);

        // Resolving in a context seen by the opponent still judges "you" as the caster.
        spell.IsTargetLegal(0, Ctx().AsSeenBy(_bob)).Should().BeTrue();
        mine.Controller = _bob;
        spell.IsTargetLegal(0, Ctx()).Should().BeFalse("CR 608.2b: no longer controlled by the spell's controller");
    }

    [Fact]
    public async Task ACopyOfTheSpell_IsRecheckedToo()
    {
        var small = Creature(_bob, "Small One", 1, 1);
        var actedOn = new List<object>();
        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[] { new TargetRequest("target creature with power 2 or less", 1, 1, Array.Empty<object>()) },
            EffectFactory: p => new IEffect[] { Fx.Inline("record", () => actedOn.AddRange(p.Targets.SelectMany(s => s).OfType<Permanent>())) });
        var spell = await CastAsync(def, small);
        SpellCopier.PushCopyOfTopSpell(_stack, spell);

        small.BasePower = 3;
        await _resolver.ResolveTopAsync(_stack, game: Ctx());

        actedOn.Should().BeEmpty("CR 608.2b / 707.10: the copy's only target no longer meets its rider");
    }

    [Fact]
    public void ARequestWithItsOwnPoolOrGatherer_IsNotJudgedByTheDescription()
    {
        var c = Creature(_bob, "Any", 3, 3);
        var withPool = new TargetRequest("target creature with power 2 or less", 1, 1, new object[] { c });
        var withGatherer = new TargetRequest("target creature with power 2 or less", 1, 1, Array.Empty<object>(),
            CandidateGatherer: _ => new object[] { c });
        TargetCandidateService.StillMeetsTextReadRequest(withPool, c, Ctx(), _alice, null).Should().BeNull();
        TargetCandidateService.StillMeetsTextReadRequest(withGatherer, c, Ctx(), _alice, null).Should().BeNull();
        TargetCandidateService.StillMeetsTextReadRequest(
            new TargetRequest("target creature with power 2 or less", 1, 1, Array.Empty<object>()), c, Ctx(), _alice, null)
            .Should().BeFalse();
    }
}
