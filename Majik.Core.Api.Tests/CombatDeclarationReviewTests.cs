using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class CombatDeclarationReviewTests
{
    private const int Seed = 5584;

    [Fact]
    public async Task AReviewWithoutALegalSuggestionStillOffersTheOrdinaryEditor()
    {
        using var game = new TestGame();
        var remote = new RemoteAgent(game.Alice);
        var decision = new DeclareAttackers(game.Alice, new DecisionContext(DecisionReason.Attackers),
            new AttackRequest(game.Alice, [], game.Game.Players));
        var pending = ((ICorrectionDecider)remote).Correct(
            new DecisionCorrection<CombatPlan>(1, decision, "Attack reversed.", null), CancellationToken.None);
        remote.PendingPayload!.Notice.Should().Contain("Enter a legal declaration");
        remote.PendingPayload.ProposedAttackers.Should().BeNull();
        pending.IsCompleted.Should().BeFalse();
        remote.Submit(new DeclareAttackersCommand([]) { PlayerId = game.Alice.Id });
        (await pending.WaitAsync(HangGuard.Bound)).Attackers.Should().BeEmpty();
    }

    [Fact]
    public async Task TheEffectiveChooserCanDeclineAnEditThenPayForATaxedAttack()
    {
        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
        using var game = new Attacks(controlled: true);
        var review = await game.ReachReview();
        game.CheckReview(review);

        await game.Decline(review);
        var renewed = await game.Prompts.Next(nameof(DeclareAttackersCommand));
        game.CheckReview(renewed);
        game.Reversals.Should().HaveCount(9);
        renewed.Notice.Should().Be(review.Notice);

        var payment = await game.OfferPayment(renewed);
        await game.Prompts.Submit(payment, new ChooseYesNoCommand(true));
        var mana = await game.Prompts.Next(nameof(ChooseManaCommand));
        mana.PlayerId.Should().Be(review.PlayerId);
        var before = game.Facade.Log.Count;
        await Assert.ThrowsAsync<ManaPaymentRefusedException>(() =>
            game.Prompts.Submit(mana, new ChooseManaCommand([game.Lands[0].InstanceId])));
        game.Facade.Log.Count.Should().Be(before);
        game.Lands.Should().OnlyContain(l => !l.IsTapped);
        game.Taps.Should().BeEmpty();
        game.Declared.Should().BeEmpty();
        await game.Prompts.Submit(mana, new ChooseManaCommand(game.Lands.Select(l => l.InstanceId).ToArray()));

        game.Declared.Should().ContainSingle().Which.DefendingPlayerOrPlaneswalker.Should().Be(game.Table.Bob);
        game.Lands.Should().OnlyContain(l => l.IsTapped);
        game.Facade.Log.Count.Should().Be(before + 1);

        var saved = JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(game.Facade.SaveSnapshot()))!;
        using var replayIds = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
        var attacks = new List<CreatureAttacksEvent>();
        using var replay = await GameFacade.FromSnapshot(saved, () => AttackTable(controlled: true).Facade,
            onFacadeCreated: f => f.EventBus.Subscribe<CreatureAttacksEvent>(attacks.Add)).WaitAsync(HangGuard.Bound);
        var attack = attacks.Should().ContainSingle().Which;
        attack.Attacker.InstanceId.Should().Be(game.Juggernaut.InstanceId);
        attack.DefendingPlayerOrPlaneswalker.Should().BeSameAs(replay.Bob);
        replay.Log.Count.Should().Be(saved.Log.Count);
        // A rebuilt planeswalker has fresh ability IDs. Compare the game state, including taps and mana.
        static string State(GameFacade f) => StateFingerprint.Of(f.Seats, f.LiveStack, f.Triggers.PendingCount);
        State(replay).Should().Be(State(game.Facade));
    }

    [Fact]
    public async Task TwoCombatForksCannotAnswerTheLiveEmptyProposal()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Propaganda"]));
        using var facade = table.Facade;
        using var prompts = new PromptFeed(facade);
        var bears = table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var attacks = new List<CreatureAttacksEvent>();
        facade.EventBus.Subscribe<CreatureAttacksEvent>(attacks.Add);
        await facade.StartFullGameAsync(maxTurns: 1, rng: new GameRandom(Seed));
        for (var i = 0; i < 8; i++)
        {
            await prompts.Submit(await prompts.Next(nameof(DeclareAttackersCommand)),
                new DeclareAttackersCommand([new(bears.InstanceId, table.Bob.Id)]));
            await prompts.Submit(await prompts.Next(nameof(ChooseYesNoCommand)), new ChooseYesNoCommand(false));
        }
        var review = await prompts.Next(nameof(DeclareAttackersCommand));
        review.ProposedAttackers.Should().BeEmpty();
        review.Notice.Should().Contain("no attacks");
        var remote = facade.RemoteAgentOf(review.PlayerId);
        var pending = remote.PendingPayload;
        var channel = facade.Game.Services.Decisions;
        var before = (channel.Asked, channel.IllegalAnswers(SeatKind.Remote), facade.Log.Count);
        foreach (var attack in new[] { false, true })
        {
            var script = new ScriptedAgent { PlainAnswers = true };
            var copy = SandboxGame.From(facade.Seats, new GameRandom(Seed),
                p => p.Id == table.Alice.Id ? script : new ScriptedAgent { PlainAnswers = true });
            var alice = copy.State.PlayerFor(table.Alice);
            var bob = copy.State.PlayerFor(table.Bob);
            var local = new List<CreatureAttacksEvent>();
            copy.Bus.Subscribe<CreatureAttacksEvent>(local.Add);
            if (attack)
            {
                script.QueueAttackers(eligible => new CombatPlan([new(eligible.Single(), bob)]));
                script.QueueYesNo(true);
            }
            await copy.ResumeAsync(PhaseStateType.Combat, alice, 1, 1).WaitAsync(HangGuard.Bound);
            if (attack)
            {
                var source = local.Should().ContainSingle().Which.Attacker;
                source.Should().NotBeSameAs(bears);
                source.Controller.Should().BeSameAs(alice);
            }
            else local.Should().BeEmpty();
            copy.Game.Services.Decisions.FallbacksTaken.Should().Be(0);
            (channel.Asked, channel.IllegalAnswers(SeatKind.Remote), facade.Log.Count).Should().Be(before);
            remote.PendingPayload.Should().BeSameAs(pending);
            attacks.Should().BeEmpty();
        }
        await prompts.Submit(review, new DeclareAttackersCommand(review.ProposedAttackers!));
        attacks.Should().BeEmpty();
        facade.Log.Count.Should().Be(before.Count + 1);
    }

    [Fact]
    public async Task TheBattleProposalReplaysAndCommitsOnlyWhenSubmitted()
    {
        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
        using var game = new Attacks();
        var review = await game.ReachReview();
        game.CheckReview(review);
        var snapshot = game.Facade.SaveSnapshot();

        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            game.Prompts.Submit(review, new DeclareAttackersCommand([])));
        rejected.Message.Should().Contain("508.1d");
        game.Prompts.Reader.TryRead(out _).Should().BeFalse();
        game.Facade.SaveSnapshot().Log.Count.Should().Be(snapshot.Log.Count);
        game.CheckReview(review);

        using var replayIds = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
        var replayAttacks = new List<CreatureAttacksEvent>();
        PromptFeed? replayPrompts = null;
        using var replay = await GameFacade.FromSnapshot(game.Facade.SaveSnapshot(), () => AttackTable().Facade,
            onFacadeCreated: f =>
            {
                replayPrompts = new PromptFeed(f);
                f.EventBus.Subscribe<CreatureAttacksEvent>(replayAttacks.Add);
            }).WaitAsync(HangGuard.Bound);
        using var replayFeed = replayPrompts!;
        var restored = await replayFeed.ReadUntil(p => p.ProposedAttackers is not null);
        restored.PlayerId.Should().Be(review.PlayerId);
        restored.Notice.Should().Be(review.Notice);
        restored.Label.Should().Be(review.Label);
        restored.ProposedAttackers.Should().Equal(review.ProposedAttackers!);
        replayAttacks.Should().BeEmpty();

        await replayFeed.Submit(restored, new DeclareAttackersCommand(restored.ProposedAttackers!));
        await game.Prompts.Submit(review, new DeclareAttackersCommand(review.ProposedAttackers!));
        replayAttacks.Should().ContainSingle().Which.Attacker.InstanceId.Should().Be(game.Juggernaut.InstanceId);
        game.Declared.Should().ContainSingle().Which.DefendingPlayerOrPlaneswalker.Should().BeSameAs(game.FreeDefender);
        replay.Log.Count.Should().Be(snapshot.Log.Count + 1);
        game.Facade.Log.Count.Should().Be(snapshot.Log.Count + 1);
    }

    [Fact]
    public async Task CancellingDuringReviewReleasesThePromptAndLeavesTheAttackUncommitted()
    {
        using var stop = new CancellationTokenSource();
        using var game = new Attacks();
        var review = await game.ReachReview(stop.Token);
        game.CheckReview(review);

        await stop.CancelAsync();
        try { await game.Facade.FullGameTask!.WaitAsync(HangGuard.Bound); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

        game.Facade.RemoteAgentOf(review.PlayerId).PendingPayload.Should().BeNull();
        game.Declared.Should().BeEmpty();
        game.Juggernaut.IsTapped.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABlockReviewKeepsTheFirstDefendersBlocksPrivateUntilBothDeclare(bool pay)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Breaker of Armies", "Runeclaw Bear"]),
            new Seat(Battlefield: ["Hill Giant"]),
            new Seat(Battlefield: ["Memnite", "Centaur Courser", "Wastes", "Wastes", "Wastes"]));
        using var facade = table.Facade;
        using var prompts = new PromptFeed(facade);
        var bears = table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var breaker = table.In(table.Alice, ZoneType.Battlefield, "Breaker of Armies");
        var runeclaw = table.In(table.Alice, ZoneType.Battlefield, "Runeclaw Bear");
        var giant = table.In(table.Bob, ZoneType.Battlefield, "Hill Giant");
        var memnite = (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Memnite");
        var courser = (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Centaur Courser");
        var services = facade.Game.Services;
        services.Effects.Register(RuleEffects.AdditionalBlocksThisTurn(memnite, 1));
        services.Effects.Register(RuleEffects.BlockEachAttackerThisTurn(memnite));
        services.Effects.Register(RuleEffects.AdditionalBlocksThisTurn(courser, 1));
        // CR 509.1c-f. Memnite must block both for free. Courser costs one for
        // the creature plus one per pair, even when the pair order is reversed.
        services.AttackRestrictions.Register(BlockCost.PerBlocker(b => b == courser ? 1 : 0));
        services.AttackRestrictions.Register(new BlockCost((b, _) => b == courser ? 1 : 0));
        var declared = new List<CreatureBlocksEvent>();
        var commits = new List<BlockersDeclaredEvent>();
        facade.EventBus.Subscribe<CreatureBlocksEvent>(declared.Add);
        facade.EventBus.Subscribe<BlockersDeclaredEvent>(commits.Add);

        await facade.StartFullGameAsync(maxTurns: 1, rng: new GameRandom(Seed));
        await prompts.Submit(await prompts.Next(nameof(DeclareAttackersCommand)), new DeclareAttackersCommand(
            [new(bears.InstanceId, table.Bob.Id), new(breaker.InstanceId, table.Carol.Id),
                new(runeclaw.InstanceId, table.Carol.Id)]));
        var first = await prompts.Next(nameof(DeclareBlockersCommand));
        first.PlayerId.Should().Be(table.Bob.Id);
        await prompts.Submit(first, new DeclareBlockersCommand([new(giant.InstanceId, bears.InstanceId)]));

        var block = await prompts.Next(nameof(DeclareBlockersCommand));
        BlockerDeclarationDto[] free = [new(memnite.InstanceId, breaker.InstanceId), new(memnite.InstanceId, runeclaw.InstanceId)];
        BlockerDeclarationDto[] paid = [.. free, new(courser.InstanceId, runeclaw.InstanceId), new(courser.InstanceId, breaker.InstanceId)];
        block.DefaultBlocks.Should().BeEquivalentTo(free);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            block.PlayerId.Should().Be(table.Carol.Id);
            block.ProposedBlockers.Should().BeNull();
            await prompts.Submit(block, new DeclareBlockersCommand(paid));
            await prompts.Submit(await prompts.Next(nameof(ChooseYesNoCommand)), new ChooseYesNoCommand(false));
            block = await prompts.Next(nameof(DeclareBlockersCommand));
        }

        block.PlayerId.Should().Be(table.Carol.Id);
        block.Notice.Should().Contain("509.1f").And.Contain("was not paid");
        block.Label.Should().Contain("Memnite").And.Contain("Breaker of Armies").And.NotContain("Hill Giant");
        block.Notice.Should().Be(block.Label);
        block.ProposedBlockers.Should().BeEquivalentTo(free);
        block.ProposedBlockers.Should().Equal(block.DefaultBlocks!);
        block.AttackerIds.Should().Equal(breaker.InstanceId, runeclaw.InstanceId);
        block.RequirementsToObey.Should().Be(3);
        block.BlockOptions!.Single(o => o.BlockerId == memnite.InstanceId).RequirementWeights.Should().Equal(2, 1);
        var option = block.BlockOptions!.Single(o => o.BlockerId == courser.InstanceId);
        option.MaxAttackers.Should().Be(2);
        option.TaxedAttackerIds.Should().Equal(breaker.InstanceId, runeclaw.InstanceId);
        declared.Should().BeEmpty();
        facade.Game.Combat!.BlockingCreatures().Should().BeEmpty();
        var logCount = facade.Log.Count;
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            prompts.Submit(block, new DeclareBlockersCommand([free[0], free[0]])));
        duplicate.Message.Should().Contain("more than once");
        for (var edit = 0; edit < 1000; edit++)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                prompts.Submit(block, new DeclareBlockersCommand([])));
            error.Message.Should().Contain("509.1c");
        }
        prompts.Reader.TryRead(out _).Should().BeFalse();
        facade.Log.Count.Should().Be(logCount);
        commits.Should().BeEmpty();

        var lands = table.Carol.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.Name == "Wastes").ToArray();
        lands.Should().HaveCount(3).And.OnlyContain(l => !l.IsTapped);
        var submitted = pay ? paid : block.ProposedBlockers!;
        await prompts.Submit(block, new DeclareBlockersCommand(submitted));
        if (pay)
        {
            var payment = await prompts.Next(nameof(ChooseYesNoCommand));
            payment.YesNoView!.Question.Should().Contain("{3}");
            await prompts.Submit(payment, new ChooseYesNoCommand(true));
            declared.Should().BeEmpty();
            await prompts.Submit(await prompts.Next(nameof(ChooseManaCommand)),
                new ChooseManaCommand(lands.Select(l => l.InstanceId).ToArray()));
            lands.Should().OnlyContain(l => l.IsTapped);
        }
        else lands.Should().OnlyContain(l => !l.IsTapped);
        declared.Select(e => new BlockerDeclarationDto(e.Blocker.InstanceId, e.BlockedAttacker.InstanceId))
            .Should().Equal(submitted.Prepend(new BlockerDeclarationDto(giant.InstanceId, bears.InstanceId)));
        commits.Should().ContainSingle();
        facade.Log.Count.Should().Be(logCount + (pay ? 3 : 1));
    }

    private static LiveTable AttackTable(bool controlled = false)
    {
        var table = controlled
            ? LiveTable.Create(new Seat(Battlefield: ["Juggernaut", "Wastes", "Wastes"]),
                new Seat(Battlefield: ["Propaganda", "Jace Beleren"]), new Seat(Battlefield: ["Propaganda"]))
            : LiveTable.Create(new Seat(Battlefield: ["Juggernaut", "Wastes", "Wastes", "Invasion of Gobakhan // Lightshield Array"]),
                new Seat(Battlefield: ["Propaganda"]));
        if (controlled) table.Facade.Game.Services.ControlPlayers.GrantControl(table.Carol, table.Alice);
        return table;
    }

    private sealed class Attacks : IDisposable
    {
        private readonly Guid _chooser;

        public Attacks(bool controlled = false)
        {
            Table = AttackTable(controlled);
            _chooser = controlled ? Table.Carol.Id : Table.Alice.Id;
            Juggernaut = (Permanent)Table.In(Table.Alice, ZoneType.Battlefield, "Juggernaut");
            FreeDefender = controlled
                ? Table.In(Table.Bob, ZoneType.Battlefield, "Jace Beleren")
                : Table.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == "Invasion of Gobakhan");
            Lands = Table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.Name == "Wastes").ToArray();
            Prompts = new PromptFeed(Facade);
            Facade.EventBus.Subscribe<CreatureAttacksEvent>(Declared.Add);
            Facade.EventBus.Subscribe<PermanentTappedEvent>(Taps.Add);
            Facade.EventBus.Subscribe<DeclarationReversedEvent>(Reversals.Add);
        }

        public LiveTable Table { get; }
        public GameFacade Facade => Table.Facade;
        public Permanent Juggernaut { get; }
        public ICard FreeDefender { get; }
        public Permanent[] Lands { get; }
        public PromptFeed Prompts { get; }
        public List<CreatureAttacksEvent> Declared { get; } = [];
        public List<PermanentTappedEvent> Taps { get; } = [];
        public List<DeclarationReversedEvent> Reversals { get; } = [];

        public async Task<PromptDto> ReachReview(CancellationToken ct = default)
        {
            await Facade.StartFullGameAsync(maxTurns: 1, ct: ct, rng: new GameRandom(Seed));
            var prompt = await Prompts.Next(nameof(DeclareAttackersCommand));
            for (var attempt = 0; attempt < 8; attempt++)
            {
                prompt.ProposedAttackers.Should().BeNull();
                await Decline(prompt, cancelPayment: attempt == 7);
                prompt = await Prompts.Next(nameof(DeclareAttackersCommand));
            }
            Reversals.Should().HaveCount(8);
            return prompt;
        }

        public async Task<PromptDto> OfferPayment(PromptDto prompt)
        {
            await Prompts.Submit(prompt, new DeclareAttackersCommand([new(Juggernaut.InstanceId, Table.Bob.Id)]));
            var payment = await Prompts.Next(nameof(ChooseYesNoCommand));
            payment.PlayerId.Should().Be(_chooser);
            payment.YesNoView!.Question.Should().Contain("{2}");
            Juggernaut.IsTapped.Should().BeTrue("the declaration holds the tap during payment");
            Declared.Should().BeEmpty();
            return payment;
        }

        public async Task Decline(PromptDto prompt, bool cancelPayment = false)
        {
            var payment = await OfferPayment(prompt);
            await Prompts.Submit(payment, new ChooseYesNoCommand(cancelPayment));
            if (cancelPayment)
                await Prompts.Submit(await Prompts.Next(nameof(ChooseManaCommand)), new CancelCastCommand());
        }

        public void CheckReview(PromptDto review)
        {
            review.PlayerId.Should().Be(_chooser);
            Facade.Game.LastDeparturePoint.Should().Match<DeparturePoint>(
                point => point.Phase == DeparturePhase.Correction && point.Attempt == 1);
            review.Notice.Should().Contain("508.1j").And.Contain("was not paid");
            review.Label.Should().Contain("Juggernaut").And.Contain(FreeDefender.Name);
            review.Notice.Should().Be(review.Label);
            review.ProposedAttackers.Should().Equal(new AttackerDeclarationDto(Juggernaut.InstanceId, FreeDefender.InstanceId));
            Declared.Should().BeEmpty();
            Taps.Should().BeEmpty();
            Juggernaut.IsTapped.Should().BeFalse();
            Lands.Should().OnlyContain(l => !l.IsTapped);
            Table.Alice.ManaPool.Units.Should().BeEmpty();
        }

        public void Dispose()
        {
            Prompts.Dispose();
            Facade.Dispose();
        }
    }

    private sealed class PromptFeed : IDisposable
    {
        private readonly GameFacade _facade;
        private readonly Channel<PromptDto> _prompts = Channel.CreateUnbounded<PromptDto>();
        private readonly IDisposable _subscription;
        public ChannelReader<PromptDto> Reader => _prompts.Reader;

        public PromptFeed(GameFacade facade)
        {
            _facade = facade;
            _subscription = facade.SubscribePrompts(p => _prompts.Writer.TryWrite(p));
        }

        public Task Submit(PromptDto prompt, GameCommand command) =>
            _facade.SubmitAsync(command with { PlayerId = prompt.PlayerId }).WaitAsync(HangGuard.Bound);

        public async Task<PromptDto> Next(string kind)
        {
            while (true)
            {
                var p = await ReadUntil(_ => true);
                if (p.ExpectedKinds.Contains(kind)) return p;
                await Submit(p, SnapshotReplayTests.NextCommand(_facade, p));
            }
        }

        public async Task<PromptDto> ReadUntil(Func<PromptDto, bool> matches)
        {
            while (true)
            {
                var read = Reader.ReadAsync().AsTask();
                if (await Task.WhenAny(read, _facade.FullGameTask!).WaitAsync(HangGuard.Bound) != read)
                {
                    await _facade.FullGameTask!;
                    throw new InvalidOperationException("The game ended before the expected prompt.");
                }
                var p = await read;
                if (matches(p)) return p;
            }
        }

        public void Dispose() => _subscription.Dispose();
    }
}
