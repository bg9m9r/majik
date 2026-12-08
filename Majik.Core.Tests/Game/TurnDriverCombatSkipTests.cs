using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// Combat fast-path coverage — when the active player has zero eligible
/// attackers, TurnDriver MUST NOT call DeclareAttackersAsync. Mirrors the
/// "skip combat" UX shipped by MTG Arena / MTGO: there is nothing to
/// declare, so don't pop a modal. Honours the FullControl override
/// (everything prompts when FC is on).
/// </summary>
public class TurnDriverCombatSkipTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private void SeatAgents(CountingAgent aliceAgent)
    {
        _game.SetAgent(_alice, aliceAgent);
        _game.SetAgent(_bob, new DeterministicBotAgent());
    }

    private void SeedLibrary(Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            _game.Place(p, "Mountain", ZoneType.Library);
        }
    }

    [Fact]
    public async Task NoEligibleAttackers_DefaultPrefs_DeclareAttackersAsyncNotCalled()
    {
        // Alice's only creature is tapped and will get re-tapped on the
        // pre-combat-main step transition (mid-turn) so it can't attack
        // even after untap. Zero eligible attackers → the engine MUST
        // skip the DeclareAttackers prompt.
        var bear = (Creature)_game.Place(_alice, "Grizzly Bears");
        // Re-tap the bear when we hit the precombat main, so it survives
        // the upstream UntapStep with IsTapped == true. This simulates
        // (in a test-friendly way) a creature that was tapped by an
        // opponent's effect mid-turn.
        _game.Services.EventBus.Subscribe<Majik.Core.Events.StepStartedEvent>(e =>
        {
            if (e.StepType == StepStateType.PreCombatMain && !bear.IsTapped)
            {
                bear.Tap();
            }
        });
        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        var alice = new CountingAgent();
        SeatAgents(alice);

        await _game.RunTurnAsync(_alice, turn: 2);

        alice.DeclareAttackersCalls.Should().Be(0,
            "a tapped creature is not a legal attacker (CR 508.1c), so the prompt MUST be skipped");
    }

    [Fact]
    public async Task EmptyBoard_DefaultPrefs_DeclareAttackersAsyncNotCalled()
    {
        // No creatures at all → trivially no eligible attackers → skip.
        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        var alice = new CountingAgent();
        SeatAgents(alice);

        await _game.RunTurnAsync(_alice, turn: 2);

        alice.DeclareAttackersCalls.Should().Be(0);
    }

    [Fact]
    public async Task UnsickCreature_StillPromptsDeclareAttackers()
    {
        // Aggressive creature with no sickness — must still prompt; the
        // human (or bot) may have legitimate "don't attack" reasons (e.g.
        // hold back to block) but the choice is theirs.
        var bear = (Creature)_game.Place(_alice, "Grizzly Bears");
        bear.HasSummoningSickness = false;
        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        var alice = new CountingAgent();
        SeatAgents(alice);

        await _game.RunTurnAsync(_alice, turn: 2);

        alice.DeclareAttackersCalls.Should().Be(1);
    }

    [Fact]
    public async Task FullControl_ON_StillPromptsEvenWithNoAttackers()
    {
        // FullControl ON is the "give me every prompt" toggle. Even with
        // no eligible attackers (empty board), MUST prompt. Empty board
        // keeps the test setup simple — the only requirement is that the
        // active player has zero eligible attackers when combat begins.
        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        var alice = new CountingAgent();
        // The preferences are a constructor argument of the driver.
        var driver = new TurnDriver(
            _game.Players,
            new Dictionary<Player, IPlayerAgent> { [_alice] = alice, [_bob] = new DeterministicBotAgent() },
            _game.Services.Stack, _game.Services.Zones, _game.Services.Triggers, _game.Services.Resolver,
            _game.Services.StateBasedActions, _game.Services.Priority, _game.Services.Combat,
            continuousEffects: _game.Services.Effects,
            eventBus: _game.Services.EventBus,
            landDropTracker: _game.Services.LandDrops,
            autoPassPrefsProvider: _ => new FullControlPrefs());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

        alice.DeclareAttackersCalls.Should().Be(1,
            "FullControl overrides the auto-skip");
    }

    private sealed class FullControlPrefs : Majik.Core.Game.IAutoPassPrefsView
    {
        public bool FullControl => true;
        public IReadOnlyDictionary<string, string> PhaseStops { get; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// Agent that delegates to DeterministicBotAgent for every prompt
    /// except DeclareAttackersAsync, which it counts. The count drives
    /// each test's assertion.
    /// </summary>
    private sealed class CountingAgent : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        private readonly DeterministicBotAgent _inner = new();
        public int DeclareAttackersCalls { get; private set; }

        public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
        {
            DeclareAttackersCalls++;
            return _inner.DeclareAttackersAsync(ctx, eligibleAttackers, ct);
        }

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
            => _inner.ChoosePriorityActionAsync(ctx, ct);
        public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
            => _inner.ChooseMulliganAsync(ctx, hand, mulligansTaken, ct);
        public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
            => _inner.ChooseCardsToBottomAsync(ctx, hand, countToBottom, ct);
        public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
            => _inner.ChooseTargetsAsync(ctx, request, ct);
        public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
            => _inner.ChooseXAsync(ctx, source, ct);
        public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null, CancellationToken ct = default)
            => _inner.ChooseModeAsync(ctx, modes, modeIntents, ct);
        public Task<IReadOnlyList<Majik.Core.Abilities.ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<Majik.Core.Abilities.ITriggeredAbility> mine, CancellationToken ct = default)
            => _inner.OrderTriggersAsync(ctx, mine, ct);
        public Task<Majik.Core.Players.Agents.ManaPayment> ChooseManaSourcesAsync(GameContext ctx, Majik.Core.ValueObjects.ManaCost cost, CancellationToken ct = default)
            => _inner.ChooseManaSourcesAsync(ctx, cost, ct);
        public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
            => _inner.DeclareBlockersAsync(ctx, attackers, eligibleBlockers, ct);
        public Task<Majik.Core.Keywords.ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => _inner.ChooseScryDecisionAsync(ctx, peeked, ct);
        public Task<Majik.Core.Keywords.SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => _inner.ChooseSurveilDecisionAsync(ctx, peeked, ct);
    }
}
