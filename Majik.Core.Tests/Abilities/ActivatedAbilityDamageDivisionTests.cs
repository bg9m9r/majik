using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// CR 601.2d / CR 119.4 — the divide-damage prompt for an ACTIVATED / loyalty
/// ability (the activated-ability analogue of the cast-time
/// <see cref="SpellCastFlow"/> seam and the triggered-ability
/// <see cref="TriggerManager"/> seam). An activated ability that "deals N damage
/// divided as you choose among …" declares a <see cref="DamageDivisionSpec"/>;
/// the activation stages (CR 601.2d) prompt the activating player's agent for the per-target
/// split right after targets are chosen, records it via
/// <see cref="ActivatedAbility.SetChosenDamageDivision"/>, and
/// the activation mirrors it onto the stack copy so resolution
/// deals the announced amounts via <see cref="ResolutionContext.DamageDivision"/>
/// instead of an even split.
/// </summary>
public class ActivatedAbilityDamageDivisionTests
{
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private GameContext Ctx() => _game.Context();

    private ActivatedAbility BuildDividedDamageAbility(Creature source, int total)
    {
        var effect = new Effect(
            "deal divided damage",
            rc => { Majik.Core.Primitives.Fx.DealDividedDamageAny(rc, total, source); return ValueTask.CompletedTask; });
        return new ActivatedAbility(
            source: source,
            controller: _alice,
            costs: null,
            effects: new IEffect[] { effect },
            targetRequests: new[] { new TargetRequest("any target", 1, 3, System.Array.Empty<object>()) },
            damageDivision: new DamageDivisionSpec(total, TargetSlotIndex: 0));
    }

    [Fact]
    public void DamageDivisionSpec_CarriedOnAbility()
    {
        var source = new Creature("Titan", "4RR", 6, 6) { Owner = _alice };
        var ability = BuildDividedDamageAbility(source, 3);

        ability.DamageDivision.Should().NotBeNull();
        ability.DamageDivision!.TotalDamage.Should().Be(3);
        ability.ChosenDamageDivision.Should().BeNull("nothing announced yet");
    }

    [Fact]
    public void SetChosenDamageDivision_RecordsSplit()
    {
        var source = new Creature("Titan", "4RR", 6, 6) { Owner = _alice };
        var ability = BuildDividedDamageAbility(source, 3);

        var split = new[]
        {
            new DamageAllocation(_alice, 0, 1),
            new DamageAllocation(_bob, 1, 2),
        };
        ability.SetChosenDamageDivision(split);

        ability.ChosenDamageDivision.Should().BeEquivalentTo(split);
    }

    [Fact]
    public void RebindTo_PreservesDamageDivisionSpec()
    {
        var source = new Creature("Titan", "4RR", 6, 6) { Owner = _alice };
        var ability = BuildDividedDamageAbility(source, 3);
        var newSource = new Creature("Other", "4RR", 6, 6) { Owner = _bob };

        var rebound = ability.RebindTo(newSource, _bob);

        rebound.DamageDivision.Should().NotBeNull();
        rebound.DamageDivision!.TotalDamage.Should().Be(3);
        // CR 601.2d — the per-activation chosen split is NOT carried over (it is
        // re-announced per activation); only the declarative spec survives.
        rebound.ChosenDamageDivision.Should().BeNull();
    }

    private sealed class DividingAgent(Player first, Player second) : StubAgent, IPlayerAgent
    {
        public Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<object>>([first, second]);

        public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(
            GameContext? ctx, ICard source, int totalDamage, IReadOnlyList<object> targets, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<int>>([1, 2]);
    }

    [Fact]
    public async Task Activation_PutsTheAnnouncedDivision_OnTheStackObject()
    {
        var source = _game.Place(_alice, new Creature("Titan", "4RR", 6, 6));
        var ability = BuildDividedDamageAbility(source, 3);
        _game.SetTurn(_alice);
        _game.SetAgent(_alice, new DividingAgent(_alice, _bob));

        // CR 601.2d — announced with the targets, kept by the stack object.
        (await _game.ActivateAsync(_alice, ability)).Should().BeTrue();

        _stack.Count.Should().Be(1);
        var stackObject = (ActivatedAbility)_stack.Top!;
        stackObject.ChosenDamageDivision.Should().NotBeNull();
        stackObject.ChosenDamageDivision!.Should().HaveCount(2);

        var aliceL = _alice.LifeTotal;
        var bobL = _bob.LifeTotal;
        await stackObject.ResolveAsync(agent: null, game: Ctx());

        _alice.LifeTotal.Should().Be(aliceL - 1, "the announced split assigned Alice 1");
        _bob.LifeTotal.Should().Be(bobL - 2, "the announced split assigned Bob 2");
    }

    [Fact]
    public async Task ResolveAsync_NoChosenDivision_FallsBackToEvenSplit()
    {
        // No SetChosenDamageDivision (the no-agent dispatcher path / single
        // target). Fx.DealDividedDamageAny degenerates to the even split:
        // 3 among two targets → 2/1 (remainder front-loaded).
        var source = _game.Place(_alice, new Creature("Titan", "4RR", 6, 6));
        var ability = BuildDividedDamageAbility(source, 3);
        ability.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { _alice, _bob } });

        var aliceL = _alice.LifeTotal;
        var bobL = _bob.LifeTotal;
        await ability.ResolveAsync(agent: null, game: Ctx());

        _alice.LifeTotal.Should().Be(aliceL - 2, "even split front-loads the remainder");
        _bob.LifeTotal.Should().Be(bobL - 1);
    }

    [Fact]
    public async Task DispatchPrompt_PromptsAgent_AndDealsAnnouncedSplit()
    {
        // Exercise the shared dispatch-prompt helper (DamageDivisionDefaults.PromptAsync)
        // the activated/loyalty dispatchers call: it prompts the agent and
        // produces the per-target allocations the resolution deals verbatim.
        var source = _game.Place(_alice, new Creature("Titan", "4RR", 6, 6));
        var ability = BuildDividedDamageAbility(source, 3);

        var agent = new ScriptedAgent();
        agent.QueueDamageDivision(1, 2); // Alice 1, Bob 2 — NOT the 2/1 even split

        IReadOnlyList<object> targets = new object[] { _alice, _bob };
        var division = await DamageDivisionDefaults.PromptAsync(
            agent, Ctx(), source, ability.DamageDivision!.TotalDamage, targets);

        division.Should().NotBeNull();
        ability.SetChosenTargets(new[] { targets });
        ability.SetChosenDamageDivision(division);

        var aliceL = _alice.LifeTotal;
        var bobL = _bob.LifeTotal;
        await ability.ResolveAsync(agent: agent, game: Ctx());

        _alice.LifeTotal.Should().Be(aliceL - 1, "agent announced Alice 1");
        _bob.LifeTotal.Should().Be(bobL - 2, "agent announced Bob 2");
    }
}
