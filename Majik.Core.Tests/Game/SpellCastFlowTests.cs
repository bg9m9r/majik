using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Spells;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Game;

/// <summary>
/// Rule 601 spell-casting steps run via agent prompts in order:
/// modes → X → targets → mana → push to stack.
/// </summary>
public class SpellCastFlowTests
{
    private readonly TestGame _game = new();
    private readonly SpellCastFlow _flow;
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public SpellCastFlowTests()
    {
        _flow = new SpellCastFlow(_stack, _game.Services.Zones, _bus);
    }

    [Fact]
    public async Task VanillaSpell_NoPrompts_LandsOnStack_FiresSpellCastEvent()
    {
        var bolt = _game.Place(_alice, new Instant("Bolt", "R"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);

        SpellCastEvent? cast = null;
        _bus.Subscribe<SpellCastEvent>(e => cast = e);

        var spell = await _flow.CastAsync(_alice, bolt,
            SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()),
            agent, NewContext());

        bolt.Zone.Should().Be(ZoneType.Stack);
        _stack.Count.Should().Be(1);
        _stack.Top.Should().BeSameAs(spell);
        cast.Should().NotBeNull();
    }

    [Fact]
    public async Task HandCast_CardIsOnStack_WhenEffectFactoryObservesIt_CR601_2a()
    {
        // CR 601.2a — "the player moves the spell from where it is to the
        // stack" is the FIRST proposal step. For a hand-sourced cast the card
        // must therefore already reside in the Stack zone by the time later
        // proposal steps run (mode/X/target choice, cost determination,
        // EffectFactory). A cast-time observer (a "whenever you cast" watcher
        // or a self-referential effect) must see the card on the stack, not
        // still in hand.
        var bolt = _game.Place(_alice, new Instant("Bolt", "R"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);

        ZoneType? zoneSeenByEffectFactory = null;
        var def = SpellDefinition.Vanilla(_ =>
        {
            zoneSeenByEffectFactory = bolt.Zone;
            return Array.Empty<IEffect>();
        });

        await _flow.CastAsync(_alice, bolt, def, agent, NewContext());

        zoneSeenByEffectFactory.Should().Be(ZoneType.Stack,
            "CR 601.2a — the card moves to the stack as the FIRST step, so a "
            + "cast-time observer must see it on the stack, not in hand");
    }

    [Fact]
    public async Task TargetedSpell_PromptsForTargets_InOrder_AttachesTargets()
    {
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
        var bolt = _game.Place(_alice, new Instant("Bolt", "R"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bear });
        agent.QueueMana(PaymentAnswer.Proposed);

        var capturedTargets = new List<object>();
        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                new TargetRequest("creature", 1, 1, new[] { (object)bear }),
            },
            EffectFactory: p =>
            {
                capturedTargets.AddRange(p.Targets.SelectMany(t => t));
                return Array.Empty<IEffect>();
            });

        var spell = await _flow.CastAsync(_alice, bolt, def, agent, NewContext());

        capturedTargets.Should().ContainSingle().Which.Should().BeSameAs(bear);
        spell.Should().NotBeNull();
    }

    [Fact]
    public async Task TargetedSpell_PublishesTargetsChosenEvent_WithSpellAndChosenTargets()
    {
        // CR 115.6 / 603.6c — once a spell's targets are locked in (CR 601.2c)
        // the engine must broadcast that the chosen permanents "became the
        // target", so battlefield-attached "becomes the target of a spell"
        // triggers (Ward — CR 702.21e, Bonecrusher Giant's Stomp, etc.) can
        // fire. The live cast path is SpellCastFlow; without this broadcast the
        // whole becomes-targeted family is dead on the real engine.
        var bear = _game.Place(_bob, new Creature("Bear", "1G", 2, 2));
        var bolt = _game.Place(_alice, new Instant("Bolt", "R"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bear });
        agent.QueueMana(PaymentAnswer.Proposed);

        TargetsChosenEvent? targeted = null;
        _bus.Subscribe<TargetsChosenEvent>(e => targeted = e);

        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                new TargetRequest("creature", 1, 1, new[] { (object)bear }),
            },
            EffectFactory: _ => Array.Empty<IEffect>());

        var spell = await _flow.CastAsync(_alice, bolt, def, agent, NewContext());

        targeted.Should().NotBeNull(
            "SpellCastFlow must broadcast a TargetsChosenEvent so becomes-targeted "
            + "triggers (Ward, CR 702.21e) fire on the live cast path");
        targeted!.StackObject.Should().BeSameAs(spell);
        targeted.Targets.Should().ContainSingle()
            .Which.Should().BeOfType<Target>()
            .Which.TargetObject.Should().BeSameAs(bear);
    }

    [Fact]
    public async Task UntargetedSpell_DoesNotPublishTargetsChosenEvent()
    {
        var bolt = _game.Place(_alice, new Instant("Bolt", "R"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);

        TargetsChosenEvent? targeted = null;
        _bus.Subscribe<TargetsChosenEvent>(e => targeted = e);

        await _flow.CastAsync(_alice, bolt,
            SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()),
            agent, NewContext());

        targeted.Should().BeNull(
            "an untargeted spell chooses no targets — no TargetsChosenEvent");
    }

    [Fact]
    public async Task XSpell_PromptsForX_PassesValueToEffectFactory()
    {
        var fireball = _game.Place(_alice, new Instant("Fireball", "X{R}"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueX(3);
        agent.QueueMana(PaymentAnswer.Proposed);

        int? capturedX = null;
        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: true,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: p => { capturedX = p.X; return Array.Empty<IEffect>(); });

        await _flow.CastAsync(_alice, fireball, def, agent, NewContext());

        capturedX.Should().Be(3);
    }

    [Fact]
    public async Task ModalSpell_PromptsForMode_PassesIndexToEffectFactory()
    {
        var dual = _game.Place(_alice, new Instant("Dual", "1U"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueMode(1);
        agent.QueueMana(PaymentAnswer.Proposed);

        int? capturedMode = null;
        var def = new SpellDefinition(
            Modes: new[] { "draw 2", "counter target spell" },
            HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: p => { capturedMode = p.ModeIndex; return Array.Empty<IEffect>(); });

        await _flow.CastAsync(_alice, dual, def, agent, NewContext());

        capturedMode.Should().Be(1);
    }

    [Fact]
    public async Task CastAsync_ForwardsAllPlayersIntoChosenParams()
    {
        var spell = _game.Place(_alice, new Instant("AOE", "1B"), ZoneType.Hand);
        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);

        IReadOnlyList<Player>? capturedAllPlayers = null;
        var def = SpellDefinition.Vanilla(p =>
        {
            capturedAllPlayers = p.AllPlayers;
            return Array.Empty<IEffect>();
        });

        await _flow.CastAsync(_alice, spell, def, agent, NewContext());

        capturedAllPlayers.Should().NotBeNull();
        capturedAllPlayers!.Should().BeEquivalentTo(new[] { _alice, _bob });
    }

    [Fact]
    public async Task PreChosenMana_SkipsAgentPrompt_NoDoubleSourcePick()
    {
        // Regression: TurnDriver.DispatchCast prompts the agent for mana
        // sources before invoking SpellCastFlow.CastAsync. CastAsync used
        // to unconditionally prompt again — the player would see two
        // mana selection prompts per cast. When the caller supplies the
        // chosen plan the prompt is skipped.
        var bolt = _game.Place(_alice, new Instant("Bolt", "R"), ZoneType.Hand);
        _alice.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Parse("R"));
        var agent = new CountingManaAgent();
        var context = PaymentContext.For(_alice);
        var cost = TotalCost.ForCast(bolt, _alice, new[] { _alice, _bob });

        await _flow.CastAsync(
            _alice, bolt,
            SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()),
            agent, NewContext(),
            payment: CastPayment.Of(cost, Payment.Propose(cost, context)!, context));

        agent.ManaPromptCount.Should().Be(0,
            "the plan was supplied — SpellCastFlow must not re-prompt");
        _alice.ManaPool.Total.Should().Be(0, "the plan was paid");
    }

    [Fact]
    public async Task NoPreChosenMana_PromptsAgentExactlyOnce()
    {
        // Mirror of the above: when no payment is forwarded, SpellCastFlow
        // remains the canonical caster and prompts once (CR 601.2g).
        var bolt = _game.Place(_alice, new Instant("Bolt", "R"), ZoneType.Hand);
        var agent = new CountingManaAgent();

        await _flow.CastAsync(
            _alice, bolt,
            SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()),
            agent, NewContext());

        agent.ManaPromptCount.Should().Be(1,
            "no payment supplied — SpellCastFlow prompts exactly once");
    }

    private GameContext NewContext() =>
        new(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    /// <summary>
    /// Test agent that tallies how many times ChoosePaymentAsync is
    /// invoked. All other prompts return defaults; PaymentPlan.Empty is
    /// returned for mana so SpellCastFlow's payment metadata is well-formed.
    /// </summary>
    private sealed class CountingManaAgent : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        public int ManaPromptCount { get; private set; }

        public Task<PaymentAnswer> ChoosePaymentAsync(
            GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
        {
            ManaPromptCount++;
            return Task.FromResult(PaymentAnswer.Proposed);
        }

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
            => Task.FromResult(PriorityAction.Pass);
        public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
            => Task.FromResult(MulliganDecision.Keep);
        public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ICard>>(Array.Empty<ICard>());
        public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ITriggeredAbility>>(mine);
        public Task<Majik.Core.Players.Agents.CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
            => Task.FromResult(Majik.Core.Players.Agents.CombatPlan.None);
        public Task<Majik.Core.Players.Agents.BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
            => Task.FromResult(Majik.Core.Players.Agents.BlockPlan.None);
        public Task<Majik.Core.Keywords.ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.ScryAction.ScryDecision(ToBottom: peeked.ToList(), TopOrder: Array.Empty<ICard>()));
        public Task<Majik.Core.Keywords.SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.SurveilAction.SurveilDecision(ToGraveyard: peeked.ToList(), TopOrder: Array.Empty<ICard>()));
    }
}
