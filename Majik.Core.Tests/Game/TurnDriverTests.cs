using FluentAssertions;
using Majik.Core.Abilities;

using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

public class TurnDriverTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public async Task RunTurnAsync_BothBots_CompletesWithoutException()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);
        SeatAgents();

        await _game.RunTurnAsync(_alice, turn: 2);

        _stack.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task RunTurnAsync_DrawStep_DrawsACard_OnNonFirstTurn()
    {
        SeedLibrary(_alice, 3);
        SeatAgents();

        await _game.RunTurnAsync(_alice, turn: 2);

        _alice.Zones.Hand.Count.Should().Be(1);
        _alice.Zones.Library.Count.Should().Be(2);
    }

    [Fact]
    public async Task RunTurnAsync_FirstTurn_SkipsDrawStep()
    {
        SeedLibrary(_alice, 3);
        SeatAgents();

        await _game.RunTurnAsync(_alice, turn: 1);

        _alice.Zones.Hand.Count.Should().Be(0);
        _alice.Zones.Library.Count.Should().Be(3);
    }

    [Fact]
    public async Task RunTurnAsync_UntapStep_UntapsControllerPermanents()
    {
        var mountain = _game.Place(_alice, "Mountain");
        ((Permanent)mountain).Tap();
        ((Permanent)mountain).IsTapped.Should().BeTrue();
        SeedLibrary(_alice, 3);
        SeatAgents();

        await _game.RunTurnAsync(_alice, turn: 2);

        ((Permanent)mountain).IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task RunTurnAsync_AttackerWithoutBlocker_DamagesDefender()
    {
        var bear = (Creature)_game.Place(_alice, "Grizzly Bears");
        bear.HasSummoningSickness = false;
        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        var aliceAgent = new SequencedAgent();
        // priority rounds in each phase — agent passes each time
        // attackers: declare bear
        aliceAgent.AttackPlan = new CombatPlan(new[]
        {
            new Majik.Core.Players.Agents.AttackerDeclaration(bear, _bob),
        });
        var bobAgent = new SequencedAgent();
        bobAgent.BlockPlan = BlockPlan.None;

        SeatAgents(aliceAgent, bobAgent);
        await _game.RunTurnAsync(_alice, turn: 2);

        _bob.LifeTotal.Should().Be(18);
        bear.IsTapped.Should().BeTrue();
    }

    [Fact]
    public async Task RunTurnAsync_Cleanup_DiscardsDownTo7()
    {
        for (var i = 0; i < 10; i++)
        {
            _game.Place(_alice, "Mountain", ZoneType.Hand);
        }
        SeedLibrary(_alice, 3);
        SeatAgents();

        await _game.RunTurnAsync(_alice, turn: 2);

        _alice.Zones.Hand.Count.Should().Be(7);
    }

    private void SeatAgents(IPlayerAgent? aliceAgent = null, IPlayerAgent? bobAgent = null)
    {
        _game.SetAgent(_alice, aliceAgent ?? new DeterministicBotAgent());
        _game.SetAgent(_bob, bobAgent ?? new DeterministicBotAgent());
    }

    private void SeedLibrary(Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            _game.Place(p, "Mountain", ZoneType.Library);
        }
    }

    /// <summary>
    /// Bot that always passes priority but supplies pre-set combat plans.
    /// </summary>
    private sealed class SequencedAgent : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        public CombatPlan AttackPlan { get; set; } = CombatPlan.None;
        public BlockPlan BlockPlan { get; set; } = BlockPlan.None;

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
            => Task.FromResult(PriorityAction.Pass);
        public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
            => Task.FromResult(MulliganDecision.Keep);
        public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ICard>>(Array.Empty<ICard>());
        public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null, CancellationToken ct = default) => Task.FromResult(0);
        public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ITriggeredAbility>>(mine);
        public Task<Majik.Core.Players.Agents.ManaPayment> ChooseManaSourcesAsync(GameContext ctx, Majik.Core.ValueObjects.ManaCost cost, CancellationToken ct = default)
            => Task.FromResult(Majik.Core.Players.Agents.ManaPayment.Empty);
        public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
            => Task.FromResult(AttackPlan);
        public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
            => Task.FromResult(BlockPlan);
        public Task<Majik.Core.Keywords.ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.ScryAction.ScryDecision(ToBottom: peeked.ToList(), TopOrder: Array.Empty<ICard>()));
        public Task<Majik.Core.Keywords.SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.SurveilAction.SurveilDecision(ToGraveyard: peeked.ToList(), TopOrder: Array.Empty<ICard>()));
    }
}
