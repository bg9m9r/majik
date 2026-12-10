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
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task ReplaysTheChosenOrderWithFreshIds(bool repeat, bool sharedSource, bool swapProposedOrder)
    {
        var originalEffects = new List<int>();
        var restoredEffects = new List<int>();
        using var game = Position(originalEffects, repeat, sharedSource);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var saved = await PlayThroughTriggerResolution(game, originalEffects, repeat, timeout.Token);
        originalEffects.Should().Equal(repeat ? [1, 2, 1] : [1, 2]);

        using var restored = await GameFacade.FromSnapshot(saved,
            () => Position(restoredEffects, repeat, sharedSource, swapProposedOrder), ct: timeout.Token);
        restoredEffects.Should().Equal(originalEffects);
        var oldOrder = saved.Log.Select(entry => entry.Command).OfType<OrderTriggersCommand>().Single();
        var newOrder = restored.SaveSnapshot().Log.Select(entry => entry.Command).OfType<OrderTriggersCommand>().Single();
        newOrder.StackObjectIdsInOrder.Should().HaveCount(oldOrder.StackObjectIdsInOrder.Count)
            .And.OnlyHaveUniqueItems().And.NotIntersectWith(oldOrder.StackObjectIdsInOrder);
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
        using var restored = await GameFacade.Rehydrate(() => Position(restoredEffects, repeat: true), seed, log, ct: timeout.Token);
        restoredEffects.Should().Equal(1, 2, 1);
        restored.SaveSnapshot().Log.Select(l => l.Command).OfType<OrderTriggersCommand>().Single()
            .StackObjectIdsInOrder.Should().Equal(log.Select(l => l.Command).OfType<OrderTriggersCommand>().Single().StackObjectIdsInOrder);
    }

    private static GameFacade Position(List<int> effects, bool repeat, bool sharedSource = false, bool swapProposedOrder = false)
    {
        var game = LiveTable.Create(new Seat(), new Seat()).Facade;
        var firstSource = new Creature("Test source", "{1}", 1, 1);
        var secondSource = sharedSource ? firstSource : new Creature("Test source", "{1}", 1, 1);
        TriggeredAbility CreateTrigger(Creature source, int marker) =>
            new(source, game.Alice, Triggers.OnEnterBattlefieldSelf(source),
                effects: [new Effect("Record resolution.", () => effects.Add(marker))]);
        var first = CreateTrigger(firstSource, 1);
        var second = CreateTrigger(secondSource, 2);
        if (sharedSource)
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
