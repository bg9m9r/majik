using FluentAssertions;
using Majik.Core.Abilities;

using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 601.2c / CR 732.1 — a cast that fails AFTER the mana-payment step must
/// not waste the mana. CR 601.2 puts target selection (601.2c) BEFORE cost
/// payment (601.2h); if the cast becomes illegal at target collection (no
/// legal targets for a required target), CR 732.1 reverses the whole action:
/// "the entire action is reversed and any payments already made are
/// canceled... the spell returns to the zone it came from", and the player
/// "may also reverse any legal mana abilities" — i.e. lands tapped for the
/// cast untap and the pool returns to its pre-payment state.
///
/// Production bug (live bot): TurnDriver.DispatchCast paid mana BEFORE
/// SpellCastFlow.CastAsync's target collection, and the failure path only
/// rotated the hand — the bot tapped its lands, the cast failed at
/// targeting, and the mana evaporated at step end. Repeatedly observed as
/// "bot taps lands and casts nothing".
/// </summary>
public class TurnDriverCastManaRefundTests
{
    /// <summary>
    /// Failure injection: a {R} instant whose SpellDefinition requires one
    /// target but has NO legal candidates. The agent pays with a Mountain;
    /// target collection then throws (CR 601.2c). The Mountain must remain
    /// untapped and the card in hand (CR 732.1 rewind).
    /// </summary>
    [Fact]
    public async Task FailedTargeting_DoesNotWasteTappedLand_CR732Rewind()
    {
        var game = new TestGame();
        var stack = game.Services.Stack;
        var alice = game.Alice;
        var bob = game.Bob;

        // Alice's only mana source — the land the failed cast must not waste.
        var mountain = (Permanent)game.Place(alice, "Mountain");

        var bolt = game.Place(alice, new Instant("Doom Bolt", "{R}"), ZoneType.Hand);

        foreach (var p in game.Players)
        {
            for (var i = 0; i < 5; i++)
            {
                game.Place(p, "Island", ZoneType.Library);
            }
        }

        // SpellDefinition with an unfulfillable required target: min 1,
        // zero legal candidates → TargetCollection.CollectAsync throws
        // (throwOnInsufficient, CR 601.2c) AFTER TurnDriver paid the mana.
        Func<ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?> defResolver =
            (card, caster, stk) => card.Name == "Doom Bolt"
                ? new SpellDefinition(
                    Modes: Array.Empty<string>(),
                    HasVariableX: false,
                    TargetRequests: new[]
                    {
                        new TargetRequest(
                            "target creature", MinTargets: 1, MaxTargets: 1,
                            LegalCandidates: Array.Empty<object>()),
                    },
                    EffectFactory: _ => Array.Empty<IEffect>())
                : null;

        var inner = new ScriptedAgent();
        inner.QueueManaFrom(new[] { (ICard)mountain });
        inner.QueueTargets(Array.Empty<object>()); // no legal target to pick
        var aliceAgent = new MainPhaseCastAgent(inner, bolt, alice);

        var bobAgent = new ScriptedAgent();
        for (var i = 0; i < 30; i++) bobAgent.QueuePriority(PriorityAction.Pass);

        var driver = NewDriver(game, aliceAgent, bobAgent, defResolver);

        await driver.RunTurnAsync(alice, turnNumber: 2);

        // CR 732.1 — the illegal cast rewinds completely.
        alice.Zones.Hand.GetCards().Should().Contain(bolt,
            "the spell returns to the zone it came from (CR 732.1)");
        stack.Count.Should().Be(0);
        mountain.IsTapped.Should().BeFalse(
            "mana abilities activated for an illegal cast are reversed " +
            "(CR 732.1) — the land must not stay tapped for nothing");
    }

    /// <summary>
    /// Same failure injection, but the cost is covered by FLOATING mana
    /// (auto-pay-from-pool path: no source prompt at all). The pre-payment
    /// pool must be restored when the cast fails at target collection.
    /// </summary>
    [Fact]
    public async Task FailedTargeting_RestoresFloatingManaPool_CR732Rewind()
    {
        var game = new TestGame();
        var stack = game.Services.Stack;
        var alice = game.Alice;
        var bob = game.Bob;

        var bolt = game.Place(alice, new Instant("Doom Bolt", "{R}"), ZoneType.Hand);

        foreach (var p in game.Players)
        {
            for (var i = 0; i < 5; i++)
            {
                game.Place(p, "Island", ZoneType.Library);
            }
        }

        Func<ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?> defResolver =
            (card, caster, stk) => card.Name == "Doom Bolt"
                ? new SpellDefinition(
                    Modes: Array.Empty<string>(),
                    HasVariableX: false,
                    TargetRequests: new[]
                    {
                        new TargetRequest(
                            "target creature", MinTargets: 1, MaxTargets: 1,
                            LegalCandidates: Array.Empty<object>()),
                    },
                    EffectFactory: _ => Array.Empty<IEffect>())
                : null;

        var inner = new ScriptedAgent();
        inner.QueueTargets(Array.Empty<object>()); // no legal target to pick
        var aliceAgent = new PoolFloatingMainPhaseCastAgent(inner, bolt, alice);

        var bobAgent = new ScriptedAgent();
        for (var i = 0; i < 30; i++) bobAgent.QueuePriority(PriorityAction.Pass);

        var driver = NewDriver(game, aliceAgent, bobAgent, defResolver);

        await driver.RunTurnAsync(alice, turnNumber: 2);

        alice.Zones.Hand.GetCards().Should().Contain(bolt,
            "the spell returns to the zone it came from (CR 732.1)");
        stack.Count.Should().Be(0);
        // Assert the snapshot the agent took at its first priority window
        // AFTER the failed cast (same turn).
        aliceAgent.PoolAfterCastAttempt.Should().NotBeNull();
        aliceAgent.PoolAfterCastAttempt!.Value.Red.Should().Be(1,
            "payments already made are canceled (CR 732.1) — the floating " +
            "{R} stays in the pool when the cast fails at targeting");
    }

    /// <summary>
    /// CR 601.2c / 601.2h ordering, pinned at the SpellCastFlow level: the
    /// payment callback must run AFTER target collection, so a targeting
    /// failure never reaches the payment.
    /// </summary>
    [Fact]
    public async Task CastAsync_PaymentCallback_RunsAfterTargetCollection()
    {
        var game = new TestGame();
        var stack = game.Services.Stack;
        var flow = new SpellCastFlow(stack, game.Services.Zones, game.Services.EventBus);
        var alice = game.Alice;
        var bob = game.Bob;
        var bolt = game.Place(alice, new Instant("Bolt", "{R}"), ZoneType.Hand);

        var events = new List<string>();
        var agent = new TargetRecordingAgent(events, new object[] { bob });
        var ctx = new GameContext(
            alice, new[] { alice, bob }, alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, stack);

        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                new TargetRequest("any target", 1, 1, new object[] { bob }),
            },
            EffectFactory: _ => Array.Empty<IEffect>());

        alice.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Parse("{R}"));
        await flow.CastAsync(
            alice, bolt, def, agent, ctx,
            payment: CastPayment.InFlow(PaymentContext.For(alice), _ => events.Add("pay")));

        events.Should().Equal(new[] { "targets", "pay" },
            "CR 601.2c (targets) precedes CR 601.2h (payment)");
        stack.Count.Should().Be(1);
    }

    /// <summary>
    /// CR 601.2c / CR 732.1 — when target collection throws, the payment
    /// callback must never run and the card stays in hand.
    /// </summary>
    [Fact]
    public async Task CastAsync_TargetingFails_PaymentCallbackNeverRuns()
    {
        var game = new TestGame();
        var stack = game.Services.Stack;
        var flow = new SpellCastFlow(stack, game.Services.Zones, game.Services.EventBus);
        var alice = game.Alice;
        var bolt = game.Place(alice, new Instant("Bolt", "{R}"), ZoneType.Hand);

        var paid = false;
        var agent = new TargetRecordingAgent(new List<string>(), Array.Empty<object>());
        var ctx = new GameContext(
            alice, new[] { alice }, alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, stack);

        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                new TargetRequest("target creature", 1, 1, Array.Empty<object>()),
            },
            EffectFactory: _ => Array.Empty<IEffect>());

        alice.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Parse("{R}"));
        var act = async () => await flow.CastAsync(
            alice, bolt, def, agent, ctx,
            payment: CastPayment.InFlow(PaymentContext.For(alice), _ => paid = true));

        await act.Should().ThrowAsync<InvalidOperationException>();
        paid.Should().BeFalse(
            "an illegal cast must abort before the payment step (CR 732.1)");
        alice.ManaPool.Red.Should().Be(1, "nothing was paid");
        bolt.Zone.Should().Be(ZoneType.Hand);
        stack.Count.Should().Be(0);
    }

    /// <summary>
    /// CR 601.2h — a payment that cannot be made makes the cast illegal:
    /// CastAsync throws and the card never reaches the stack.
    /// </summary>
    [Fact]
    public async Task CastAsync_PaymentFails_CastIsIllegal_CardStaysInHand()
    {
        var game = new TestGame();
        var stack = game.Services.Stack;
        var flow = new SpellCastFlow(stack, game.Services.Zones, game.Services.EventBus);
        var alice = game.Alice;
        var bolt = game.Place(alice, new Instant("Bolt", "{R}"), ZoneType.Hand);

        var agent = new TargetRecordingAgent(new List<string>(), Array.Empty<object>());
        var ctx = new GameContext(
            alice, new[] { alice }, alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, stack);

        var def = new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: _ => Array.Empty<IEffect>());

        var act = async () => await flow.CastAsync(
            alice, bolt, def, agent, ctx,
            payment: CastPayment.InFlow(PaymentContext.For(alice)));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*mana payment failed*");
        bolt.Zone.Should().Be(ZoneType.Hand);
        stack.Count.Should().Be(0);
    }

    /// <summary>The game's services under a driver whose spell definitions are
    /// the test's: the failing definition is the injected failure.</summary>
    private static TurnDriver NewDriver(
        TestGame game, IPlayerAgent aliceAgent, IPlayerAgent bobAgent,
        Func<ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?> spellDefinitions) =>
        new(
            game.Players,
            new Dictionary<Player, IPlayerAgent> { [game.Alice] = aliceAgent, [game.Bob] = bobAgent },
            game.Services.Stack, game.Services.Zones, game.Services.Triggers, game.Services.Resolver,
            game.Services.StateBasedActions, game.Services.Priority, game.Services.Combat,
            continuousEffects: game.Services.Effects,
            spellDefinitionResolver: spellDefinitions,
            replacements: game.Services.Replacements,
            landDropTracker: game.Services.LandDrops,
            eventBus: game.Services.EventBus);

    /// <summary>Minimal agent: records when targets are asked and returns the
    /// canned pick; queues nothing else (no other prompt should fire).</summary>
    private sealed class TargetRecordingAgent : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        private readonly List<string> _events;
        private readonly IReadOnlyList<object> _pick;

        public TargetRecordingAgent(List<string> events, IReadOnlyList<object> pick)
        {
            _events = events;
            _pick = pick;
        }

        public Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, CancellationToken ct = default)
        {
            _events.Add("targets");
            return Task.FromResult(_pick);
        }

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
            => Task.FromResult(PriorityAction.Pass);
        public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
            => Task.FromResult(MulliganDecision.Keep);
        public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ICard>>(Array.Empty<ICard>());
        public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
            => Task.FromResult(PaymentAnswer.Proposed);
        public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> abilities, CancellationToken ct = default)
            => Task.FromResult(abilities);
        public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligible, CancellationToken ct = default)
            => Task.FromResult(new CombatPlan(Array.Empty<Majik.Core.Players.Agents.AttackerDeclaration>()));
        public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligible, CancellationToken ct = default)
            => Task.FromResult(new BlockPlan(Array.Empty<Majik.Core.Players.Agents.BlockerDeclaration>()));
        public Task<Majik.Core.Keywords.ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.ScryAction.ScryDecision(peeked, Array.Empty<ICard>()));
        public Task<Majik.Core.Keywords.SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.SurveilAction.SurveilDecision(peeked, Array.Empty<ICard>()));
    }

    /// <summary>
    /// Wraps <see cref="MainPhaseCastAgent"/> but floats {R} into the pool
    /// immediately before proposing the cast, so the auto-pay-from-pool
    /// short-circuit (no ChoosePaymentAsync prompt) is exercised. The
    /// float happens here — not in test arrange — because the turn's untap/
    /// upkeep/draw steps empty mana pools before the main phase.
    /// </summary>
    private sealed class PoolFloatingMainPhaseCastAgent : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        private readonly MainPhaseCastAgent _innerCastAgent;
        private readonly Player _self;
        private bool _floated;

        /// <summary>Pool snapshot taken at the first priority window AFTER
        /// the cast was proposed — i.e. after the dispatch failed.</summary>
        public Majik.Core.ValueObjects.ManaPool? PoolAfterCastAttempt { get; private set; }

        public PoolFloatingMainPhaseCastAgent(ScriptedAgent inner, ICard card, Player self)
        {
            _innerCastAgent = new MainPhaseCastAgent(inner, card, self);
            _self = self;
        }

        public async Task<PriorityAction> ChoosePriorityActionAsync(
            GameContext ctx, CancellationToken ct = default)
        {
            if (_floated && PoolAfterCastAttempt == null)
            {
                PoolAfterCastAttempt = _self.ManaPool;
            }
            var action = await _innerCastAgent.ChoosePriorityActionAsync(ctx, ct);
            if (!_floated && action is PriorityAction.CastSpell)
            {
                // A rejected proposal counts as a pass, so the next window is in a
                // later step: the mana is made to last, to see what the rewind left.
                _self.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Parse("{R}"),
                    lasts: Majik.Core.Mana.ManaDuration.Turn);
                _floated = true;
            }
            return action;
        }

        public Task<IReadOnlyList<object>> ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
            => _innerCastAgent.ChooseAsync(ctx, req, ct);
        public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default)
            => _innerCastAgent.ChooseYesNoAsync(question, intent, ct);
        public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
            => _innerCastAgent.ChooseMulliganAsync(ctx, hand, mulligansTaken, ct);
        public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
            => _innerCastAgent.ChooseCardsToBottomAsync(ctx, hand, countToBottom, ct);
        public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
            => _innerCastAgent.ChooseTargetsAsync(ctx, request, ct);
        public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
            => _innerCastAgent.ChooseXAsync(ctx, source, ct);
        public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
            => _innerCastAgent.ChooseModeAsync(ctx, modes, modeIntents, ct);
        public Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
            => _innerCastAgent.ChoosePaymentAsync(ctx, cost, ct);
        public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> abilities, CancellationToken ct = default)
            => _innerCastAgent.OrderTriggersAsync(ctx, abilities, ct);
        public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligible, CancellationToken ct = default)
            => _innerCastAgent.DeclareAttackersAsync(ctx, eligible, ct);
        public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligible, CancellationToken ct = default)
            => _innerCastAgent.DeclareBlockersAsync(ctx, attackers, eligible, ct);
        public Task<Majik.Core.Keywords.ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => _innerCastAgent.ChooseScryDecisionAsync(ctx, peeked, ct);
        public Task<Majik.Core.Keywords.SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => _innerCastAgent.ChooseSurveilDecisionAsync(ctx, peeked, ct);
    }
}
