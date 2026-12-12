using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class BattleAttackCommandTests
{
    private const string Invasion = "Invasion of Gobakhan // Lightshield Array";
    private const string BattleName = "Invasion of Gobakhan";
    private const int Seed = 5603;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOfferedBattleCanBeAttackedWithoutPayingItsProtectorsPropaganda(bool castBack)
    {
        // CR 310.8, 508.1b, 508.1d. The controller can attack her Siege for free.
        var table = LiveTable.Create(new Seat(Battlefield: ["Juggernaut", "Wastes", "Wastes", Invasion]),
            new Seat(Battlefield: ["Propaganda"]));
        await using var game = new CombatPrompts(table.Facade);
        var attacker = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Juggernaut");
        var battle = (Permanent)table.In(table.Alice, ZoneType.Battlefield, BattleName);

        var prompt = await game.Attackers();
        Defenders(prompt, attacker).Should().Contain(battle.InstanceId);
        await game.Submit(prompt, Attack(attacker, battle.InstanceId));
        // Waiting for the next prompt also ensures the attack has committed.
        var afterAttack = await game.Next(p => p.ExpectedKinds.Contains(nameof(PassPriorityCommand)));

        var attack = game.Declared.Should().ContainSingle().Subject;
        attack.Attacker.Should().BeSameAs(attacker);
        attack.DefendingPlayerOrPlaneswalker.Should().BeSameAs(battle);
        attack.DefendingPlayer.Should().BeSameAs(table.Bob);
        game.Seen.Should().NotContain(p => p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)));

        // CR 310.11b, 400.7, 506.4c. Even if cast, the back face isn't attacked.
        var incarnation = battle.Ref;
        await game.Submit(afterAttack, new PassPriorityCommand());
        var defeat = await game.Next(p => p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)));
        defeat.PlayerId.Should().Be(table.Alice.Id);
        await game.Submit(defeat, new ChooseYesNoCommand(castBack));
        await game.Next(p => p.ExpectedKinds.Contains(nameof(PassPriorityCommand)) &&
            (!castBack || battle.Zone == ZoneType.Battlefield));
        battle.Zone.Should().Be(castBack ? ZoneType.Battlefield : ZoneType.Exile);
        if (castBack) battle.Name.Should().Be("Lightshield Array");
        battle.Ref.Should().NotBe(incarnation);
        var combat = CombatStatus.Of(attacker)!;
        combat.IsAttacking(attacker).Should().BeTrue();
        combat.DefenderOf(attacker).Should().BeNull();
        table.Bob.LifeTotal.Should().Be(20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EachProtectorDefendsOnlyTheirOwnBattle(bool carolProtectsOriginal)
    {
        // CR 310.8b–d, 707, 802.4. Bob protects Carol's copy. Attack the original
        // if Carol protects it, or attack Carol directly if Alice protects it.
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Savannah Lions"]),
            new Seat(Hand: [Invasion], Battlefield: ["Hill Giant"]), new Seat(Battlefield: ["Hill Giant"]));
        await using var game = new CombatPrompts(table.Facade);
        var original = (Permanent)table.In(table.Bob, ZoneType.Hand, BattleName);
        var copy = await EnterOriginalAndCopy(table, original,
            carolProtectsOriginal ? table.Carol : table.Alice, table.Bob);
        var bears = table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var lions = table.In(table.Alice, ZoneType.Battlefield, "Savannah Lions");

        var prompt = await game.Attackers();
        Defenders(prompt, bears).Should().Contain(copy.InstanceId);
        if (!carolProtectsOriginal)
        {
            Defenders(prompt, bears).Should().NotContain(original.InstanceId);
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
                () => game.Submit(prompt, Attack(bears, original.InstanceId)));
            refusal.Message.Should().Contain("Illegal attack").And.Contain("508.1b");
            game.Declared.Should().BeEmpty();
        }

        var second = carolProtectsOriginal ? original.InstanceId : table.Carol.Id;
        Defenders(prompt, lions).Should().Contain(second);
        await game.Submit(prompt, new DeclareAttackersCommand(
            [new(bears.InstanceId, copy.InstanceId), new(lions.InstanceId, second)]));
        var bobBlocks = await game.Next(p => p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)));
        bobBlocks.PlayerId.Should().Be(table.Bob.Id);
        bobBlocks.AttackerIds.Should().Equal(bears.InstanceId);
        await game.Submit(bobBlocks, new DeclareBlockersCommand([]));
        var carolBlocks = await game.Next(p => p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)));
        carolBlocks.PlayerId.Should().Be(table.Carol.Id);
        carolBlocks.AttackerIds.Should().Equal(lions.InstanceId);

        var attack = game.Declared.Single(a => ReferenceEquals(a.Attacker, bears));
        attack.DefendingPlayerOrPlaneswalker.Should().BeSameAs(copy);
        attack.DefendingPlayer.Should().BeSameAs(table.Bob);
        var other = game.Declared.Single(a => ReferenceEquals(a.Attacker, lions));
        other.DefendingPlayerOrPlaneswalker.Should().BeSameAs(carolProtectsOriginal ? original : table.Carol);
        other.DefendingPlayer.Should().BeSameAs(table.Carol);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false, Skip = "Blocked by Majik-Gaming/majik#5009")]
    public async Task AnOfferedBattleIsRecheckedWhenItOrItsProtectorLeaves(bool concession, bool processDeparture)
    {
        // CR 310.8b, 508.1b, 800.4a. Change the board at the suspended prompt
        // to exercise the judge against a stale offer. No spell gets priority here.
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Hand: [Invasion]), new Seat());
        await using var game = new CombatPrompts(table.Facade);
        var battle = (Permanent)table.In(table.Bob, ZoneType.Hand, BattleName);
        await EnterBattle(table, battle, table.Carol);
        var attacker = table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var prompt = await game.Attackers();
        Defenders(prompt, attacker).Should().Contain(battle.InstanceId);

        var engine = table.Facade.Game;
        using (engine.EnterScope())
        {
            if (concession)
            {
                var left = table.Facade.ConcedeAsync(table.Carol.Id);
                if (processDeparture)
                {
                    // Also check the live judge independently of concession scheduling (#5009).
                    await engine.TakeUpConcessionsAsync(DepartureBoundary.Decision);
                    await left.WaitAsync(HangGuard.Bound);
                    table.Carol.HasLost.Should().BeTrue();
                }
            }
            else
            {
                engine.Services.Zones.MoveCardTo(battle, ZoneType.Exile);
            }
        }

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => game.Submit(prompt, Attack(attacker, battle.InstanceId)));
        refusal.Message.Should().Contain(concession ? "Illegal attack" : "Defender");
        game.Declared.Should().BeEmpty();
        await game.Submit(prompt, Attack(attacker, table.Bob.Id));
        await game.Next(p => p.ExpectedKinds.Contains(nameof(PassPriorityCommand)));
        game.Declared.Should().ContainSingle().Which.DefendingPlayer.Should().BeSameAs(table.Bob);
    }

    [Fact]
    public async Task SavedBattleAttackBindsTheSamePhysicalCardAndIncarnation()
    {
        // CR 400.7. Two same-named defender options must stay distinct on replay.
        LiveTable Position() => LiveTable.Create(
            new Seat(Battlefield: ["Grizzly Bears", Invasion, Invasion]), new Seat());
        var table = Position();
        await using var game = new CombatPrompts(table.Facade);
        var attacker = table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var battle = Battles(table.Facade)[1];
        var prompt = await game.Attackers();
        await game.Submit(prompt, Attack(attacker, battle.InstanceId));
        await game.Next(p => p.ExpectedKinds.Contains(nameof(PassPriorityCommand)));

        var saved = JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(table.Facade.SaveSnapshot()))!;
        var attack = saved.Log.Last();
        attack.Command.Should().BeOfType<DeclareAttackersCommand>();
        var defender = attack.Operands!.Single(operand => operand.Field == "DefenderId");
        defender.Key.Should().Be(saved.InstanceKeys![battle.InstanceId]);
        defender.ZoneChangeCount.Should().Be(battle.Ref.Incarnation);

        using var replayCancellation = new CancellationTokenSource();
        using var rebuilt = await GameFacade.FromSnapshot(saved, () => Position().Facade, ct: replayCancellation.Token)
            .WaitAsync(HangGuard.Bound);
        try
        {
            var rebuiltBattle = Battles(rebuilt)[1];
            rebuiltBattle.InstanceId.Should().NotBe(battle.InstanceId);
            var rebuiltAttacker = rebuilt.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
                .Single(card => card.Name == "Grizzly Bears");
            var combat = CombatStatus.Of(rebuiltAttacker);
            combat!.DefenderOf(rebuiltAttacker).Should().BeSameAs(rebuiltBattle);
            combat.DefendingPlayerOf(rebuiltAttacker).Should().BeSameAs(rebuilt.Bob);
        }
        finally
        {
            await replayCancellation.CancelAsync();
            await ObserveCancellation(rebuilt);
        }

        var wrongIncarnation = attack with
        {
            Operands = attack.Operands!.Select(operand => operand == defender
                ? operand with { ZoneChangeCount = operand.ZoneChangeCount + 1 } : operand).ToArray(),
        };
        var stale = saved with { Log = [.. saved.Log.SkipLast(1), wrongIncarnation] };
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GameFacade.FromSnapshot(stale, () => Position().Facade).WaitAsync(HangGuard.Bound));
        failure.Message.Should().Contain("DefenderId[0]").And.Contain("0 legal matches");
    }

    private static async Task<Permanent> EnterOriginalAndCopy(LiveTable table, Permanent original,
        Player originalProtector, Player copyProtector)
    {
        await EnterBattle(table, original, originalProtector);
        using var scope = table.Facade.Game.EnterScope();
        var context = ChooseProtector(table.Carol, copyProtector);
        return (await TokenFactory.CreateCopiesAsync(original, table.Carol, context)).Single();
    }

    private static async Task EnterBattle(LiveTable table, Permanent battle, Player protector)
    {
        var game = table.Facade.Game;
        using var scope = game.EnterScope();
        var controller = battle.Owner!;
        await game.Services.Zones.MoveCardAsync(battle, ZoneType.Hand, ZoneType.Battlefield,
            ChooseProtector(controller, protector), controller);
    }

    private static ResolutionContext ChooseProtector(Player controller, Player protector)
    {
        var agent = new ScriptedAgent();
        agent.QueueChoice(_ => [protector]);
        return ResolutionContext.For(controller, agent, game: null, chosenTargets: null);
    }

    private static Permanent[] Battles(GameFacade facade) =>
        facade.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == BattleName).ToArray();

    private static IReadOnlyList<Guid> Defenders(PromptDto prompt, ICard attacker) =>
        prompt.AttackOptions!.Single(option => option.AttackerId == attacker.InstanceId).DefenderIds;

    private static DeclareAttackersCommand Attack(ICard attacker, Guid defender) =>
        new([new(attacker.InstanceId, defender)]);

    private static async Task ObserveCancellation(GameFacade facade)
    {
        try { await facade.FullGameTask!.WaitAsync(HangGuard.Bound); }
        catch (OperationCanceledException) { }
    }

    private sealed class CombatPrompts : IAsyncDisposable
    {
        private readonly GameFacade _facade;
        private readonly CancellationTokenSource _stop = new();
        private readonly Channel<PromptDto> _prompts = Channel.CreateUnbounded<PromptDto>();
        private readonly IDisposable _subscription;

        public CombatPrompts(GameFacade facade)
        {
            _facade = facade;
            _subscription = facade.SubscribePrompts(p => _prompts.Writer.TryWrite(p));
            facade.EventBus.Subscribe<CreatureAttacksEvent>(Declared.Add);
        }

        public List<CreatureAttacksEvent> Declared { get; } = [];
        public List<PromptDto> Seen { get; } = [];

        public async Task<PromptDto> Attackers()
        {
            await _facade.StartFullGameAsync(maxTurns: 1, ct: _stop.Token, rng: new GameRandom(Seed));
            return await Next(p => p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)));
        }

        public async Task<PromptDto> Next(Func<PromptDto, bool> match)
        {
            while (true)
            {
                var read = _prompts.Reader.ReadAsync(_stop.Token).AsTask();
                if (await Task.WhenAny(read, _facade.FullGameTask!).WaitAsync(HangGuard.Bound) != read)
                {
                    await _facade.FullGameTask!;
                    throw new InvalidOperationException("The game ended before the requested prompt.");
                }

                var prompt = await read;
                Seen.Add(prompt);
                if (match(prompt)) return prompt;
                var answer = prompt.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))
                    ? new ChooseTargetsCommand([prompt.Candidates![0].InstanceId])
                    : SnapshotReplayTests.NextCommand(_facade, prompt);
                await Submit(prompt, answer);
            }
        }

        public Task Submit(PromptDto prompt, GameCommand command) =>
            _facade.SubmitAsync(command with { PlayerId = prompt.PlayerId }).WaitAsync(HangGuard.Bound);

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            if (_facade.FullGameTask is not null) await ObserveCancellation(_facade);
            _stop.Dispose();
            _subscription.Dispose();
            _facade.Dispose();
        }
    }
}
