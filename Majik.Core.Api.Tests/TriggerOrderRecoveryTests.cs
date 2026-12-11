using Majik.TestSupport;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

[Trait("Category", "Guard")]
public sealed class TriggerOrderRecoveryTests
{
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, true, false)]
    public async Task ReplaysTheChosenOrderWithFreshIds(bool repeat, bool sharedSource, bool swapProposedOrder, bool attach)
    {
        var originalEffects = new List<int>();
        var restoredEffects = new List<int>();
        using var game = Position(originalEffects, repeat, sharedSource, attach: attach);
        using var timeout = new CancellationTokenSource(HangGuard.Bound);
        var saved = await PlayThroughTriggerResolution(game, originalEffects, repeat, timeout.Token);
        originalEffects.Should().Equal(repeat ? [1, 2, 1] : [1, 2]);

        using var replayTimeout = new CancellationTokenSource(HangGuard.Bound);
        using var restored = await GameFacade.FromSnapshot(saved,
            () => Position(restoredEffects, repeat, sharedSource, swapProposedOrder, attach), ct: replayTimeout.Token);
        restoredEffects.Should().Equal(originalEffects);
        var oldOrder = saved.Log.Select(entry => entry.Command).OfType<OrderTriggersCommand>().Single();
        var newOrder = restored.SaveSnapshot().Log.Select(entry => entry.Command).OfType<OrderTriggersCommand>().Single();
        newOrder.StackObjectIdsInOrder.Should().HaveCount(oldOrder.StackObjectIdsInOrder.Count)
            .And.OnlyHaveUniqueItems().And.NotIntersectWith(oldOrder.StackObjectIdsInOrder);
    }

    [Fact]
    public async Task FiringCopiesResolveWithTheirOwnEventAmountsAfterRecovery()
    {
        GameFacade PositionWithFirings(List<int> effects, bool swap)
        {
            var game = LiveTable.Create(new Seat(), new Seat()).Facade;
            var source = new Creature("Test source", "{1}", 1, 1);
            game.Place(game.Alice, source, ZoneType.Battlefield);
            var ability = new TriggeredAbility(source, game.Alice, Triggers.OnEnterBattlefieldSelf(source),
                effects: [new Effect("Record the amount.", ctx =>
                {
                    effects.Add(ctx.TriggeringAmount!.Value);
                    return ValueTask.CompletedTask;
                })]);
            source.AddAbility(ability);
            var first = ability.NewFiring();
            first.SetTriggeringAmount(3);
            var second = ability.NewFiring();
            second.SetTriggeringAmount(7);
            game.Triggers.EnqueuePending(swap ? second : first);
            game.Triggers.EnqueuePending(swap ? first : second);
            return game;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var effects = new List<int>();
        using var game = PositionWithFirings(effects, false);
        var snapshot = await PlayThroughTriggerResolution(game, effects, repeat: false, timeout.Token);
        effects.Should().Equal(3, 7);
        var restoredEffects = new List<int>();
        using var restored = await GameFacade.FromSnapshot(snapshot,
            () => PositionWithFirings(restoredEffects, true), ct: timeout.Token);
        restoredEffects.Should().Equal(effects);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnmatchedEntryReportsTheCommandAndEntry(bool legacy)
    {
        var effects = new List<int>();
        using var game = Position(effects, repeat: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var saved = await PlayThroughTriggerResolution(game, effects, repeat: false, timeout.Token);
        var index = saved.Log.ToList().FindIndex(entry => entry.Command is OrderTriggersCommand);
        var log = saved.Log.ToArray();
        var bindings = log[index].TriggerEntries!;
        log[index] = log[index] with { TriggerEntries = legacy ? null : [bindings[0], bindings[0]] };
        var unmatched = saved with { InstanceKeys = legacy ? null : saved.InstanceKeys, Log = log };
        var position = legacy ? 0 : 1;
        var missingId = ((OrderTriggersCommand)log[index].Command).StackObjectIdsInOrder[position];
        var replay = () => GameFacade.FromSnapshot(unmatched, () => Position([], repeat: false), ct: timeout.Token);
        await replay.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"*command {index + 1} (OrderTriggersCommand)*StackObjectIdsInOrder[{position}]*{missingId}*");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdIdenticalRehydratePreservesOrder(bool legacy)
    {
        const int seed = 19;
        var effects = new List<int>();
        using var scope = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        using var game = Position(effects, repeat: true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var saved = await PlayThroughTriggerResolution(game, effects, repeat: true, timeout.Token);
        var restoredEffects = new List<int>();
        var log = legacy ? saved.Log.Select(entry => entry with { TriggerEntries = null }).ToArray() : saved.Log;
        using var restored = await GameFacade.Rehydrate(() => Position(restoredEffects, repeat: true), seed, log, saved.EngineBuildId, ct: timeout.Token);
        restoredEffects.Should().Equal(1, 2, 1);
        restored.SaveSnapshot().Log.Select(l => l.Command).OfType<OrderTriggersCommand>().Single()
            .StackObjectIdsInOrder.Should().Equal(log.Select(l => l.Command).OfType<OrderTriggersCommand>().Single().StackObjectIdsInOrder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyHostSnapshotRequiresEveryWireId(bool replaceSecondId)
    {
        const int seed = 19;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var originalIds = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var effects = new List<int>();
        using var game = Position(effects, repeat: false);
        var snapshot = await PlayThroughTriggerResolution(game, effects, repeat: false, timeout.Token);
        var log = snapshot.Log.ToArray();
        var index = Array.FindIndex(log, entry => entry.Command is OrderTriggersCommand);
        var order = (OrderTriggersCommand)log[index].Command;
        var ids = order.StackObjectIdsInOrder.ToArray();
        if (replaceSecondId) ids[1] = ids[0];
        log[index] = log[index] with { TriggerEntries = null, Command = order with { StackObjectIdsInOrder = ids } };
        var json = JsonSerializer.Serialize(snapshot with { Log = log, InstanceKeys = null });
        json.Should().NotContain(nameof(LoggedCommand.TriggerEntries));
        var legacy = JsonSerializer.Deserialize<GameSnapshot>(json)!;

        using var rebuiltIds = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var restoredEffects = new List<int>();
        var restore = () => GameFacade.FromSnapshot(legacy,
            () => Position(restoredEffects, repeat: false, swapProposedOrder: true), ct: timeout.Token);
        if (replaceSecondId)
        {
            await restore.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage($"*command {index + 1} (OrderTriggersCommand)*StackObjectIdsInOrder[1]*{ids[1]}*");
            restoredEffects.Should().BeEmpty();
        }
        else
        {
            using var restored = await restore();
            restoredEffects.Should().Equal(effects);
        }
    }

    private static GameFacade Position(List<int> effects, bool repeat, bool sharedSource = false, bool swapProposedOrder = false, bool attach = false)
    {
        var game = LiveTable.Create(new Seat(), new Seat()).Facade;
        var firstSource = new Creature("Test source", "{1}", 1, 1);
        var secondSource = sharedSource ? firstSource : new Creature("Test source", "{1}", 1, 1);
        TriggeredAbility CreateTrigger(Creature source, int marker) =>
            new(source, game.Alice, Triggers.OnEnterBattlefieldSelf(source),
                effects: [new Effect("Record resolution.", () => effects.Add(marker))]);
        var first = CreateTrigger(firstSource, 1);
        var second = CreateTrigger(secondSource, 2);
        if (attach)
        {
            firstSource.AddAbility(first);
            firstSource.AddAbility(second);
        }
        game.Place(game.Alice, firstSource, ZoneType.Battlefield);
        if (!sharedSource) game.Place(game.Alice, secondSource, ZoneType.Battlefield);
        if (swapProposedOrder) game.Triggers.EnqueuePending(second);
        game.Triggers.EnqueuePending(first);
        if (repeat) game.Triggers.EnqueuePending(first);
        if (!swapProposedOrder) game.Triggers.EnqueuePending(second);
        return game;
    }

    private static async Task<GameSnapshot> PlayThroughTriggerResolution(
        GameFacade game, List<int> effects, bool repeat, CancellationToken ct)
    {
        var prompts = Channel.CreateUnbounded<PromptDto>();
        using var sub = game.SubscribePrompts(p => prompts.Writer.TryWrite(p));
        await game.StartFullGameAsync(rng: new GameRandom(19), ct: ct);
        int count = repeat ? 3 : 2;
        while (true)
        {
            var prompt = await prompts.Reader.ReadAsync(ct);
            if (effects.Count == count) break;
            GameCommand answer;
            if (prompt.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(true);
            else if (prompt.TriggerOptions is { } entries)
            {
                entries.Should().HaveCount(count);
                JsonSerializer.Serialize(prompt, JsonSerializerOptions.Web).Should().NotContain("triggerEntries");
                var choices = repeat ? new[] { entries[1], entries[2], entries[0] } : entries.Reverse().ToArray();
                answer = new OrderTriggersCommand(choices.Select(e => e.TriggerId).ToArray());
            }
            else if (prompt.ExpectedKinds.Contains(nameof(PassPriorityCommand))) answer = new PassPriorityCommand();
            else throw new InvalidOperationException(string.Join("/", prompt.ExpectedKinds));
            await game.SubmitAsync(answer with { PlayerId = prompt.PlayerId }, ct);
        }
        foreach (var seat in game.Seats)
            JsonSerializer.Serialize(game.GetStateFor(seat.Id), JsonSerializerOptions.Web).Should().NotContain("triggerEntries");
        return JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(game.SaveSnapshot()))!;
    }
}
