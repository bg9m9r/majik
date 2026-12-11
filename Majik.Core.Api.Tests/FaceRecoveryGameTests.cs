using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Random;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class FaceRecoveryGameTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CurrentFableSaveRestoresResolvedChapterAtEmptyStackPriority(bool logOnly)
    {
        const string name = "Fable of the Mirror-Breaker";
        GameFacade Position() => LiveTable.Create(
            new Seat(Hand: [name], Battlefield: ["Mountain", "Mountain", "Mountain"]), new Seat()).Facade;
        using var ids = Majik.Core.Game.DeterministicIdScope.Push(new Majik.Core.Game.DeterministicIdSource(12));
        using var original = Position();
        var fable = original.Alice.Zones.Hand.GetCards().Single();
        var saved = await Drive(original, p =>
            p.LegalActions?.CastableCardIds.Contains(fable.InstanceId) == true ? LiveTable.Cast(fable) : Default(p),
            p => p.LegalActions != null && original.LiveStack.Count == 0 &&
                original.Alice.Zones.Battlefield.GetCards().Any(c => c.Name == "Goblin Shaman"));
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(saved);
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<GameSnapshot>(bytes)!;
        snapshot.EngineBuildId.Should().Be(GameSnapshot.CurrentEngineBuildId);
        using var restored = logOnly ? await GameFacade.Rehydrate(Position, snapshot.Seed, snapshot.Log, snapshot.EngineBuildId)
            : await GameFacade.FromSnapshot(snapshot, Position);
        var prioritySlot = snapshot.SeatIds!.ToList().IndexOf(snapshot.State.PriorityPlayerId!.Value);
        restored.RemoteAgentOf(restored.Seats[prioritySlot].Id).ExpectedCommandKinds.Should().Contain(typeof(PassPriorityCommand));
        restored.Log.Count.Should().Be(snapshot.Log.Count);
        restored.LiveStack.Count.Should().Be(0);
        restored.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Goblin Shaman");
        restored.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Name == name)
            .SagaState!.LoreCounters.Should().Be(1);
        restored.GetState().Phase.Should().Be(saved.State.Phase);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ResumesAtTheSavedPrompt(bool logOnly, bool firstPrompt)
    {
        GameFacade Position() => LiveTable.Create(new Seat(Hand: ["Fable of the Mirror-Breaker"]), new Seat()).Facade;
        using var ids = Majik.Core.Game.DeterministicIdScope.Push(new Majik.Core.Game.DeterministicIdSource(12));
        using var original = Position();
        PromptDto? expected = null;
        var saved = await Drive(original, Default, p =>
        {
            if (!firstPrompt && p.LegalActions is null) return false;
            expected = p;
            return true;
        }, startingSeat: 1);
        (saved.Log.Count == 0).Should().Be(firstPrompt);
        using var restored = logOnly ? await GameFacade.Rehydrate(Position, saved.Seed, saved.Log, saved.EngineBuildId, saved.StartingSeat!.Value)
            : await GameFacade.FromSnapshot(saved, Position);
        var seat = restored.Seats.Single(s => restored.RemoteAgentOf(s.Id).HasPending);
        restored.Seats.ToList().IndexOf(seat).Should().Be(original.Seats.ToList().FindIndex(s => s.Id == expected!.PlayerId));
        restored.RemoteAgentOf(seat.Id).ExpectedCommandKinds!.Select(t => t.Name).Should().Equal(expected!.ExpectedKinds);
        restored.GetState().Phase.Should().Be(saved.State.Phase);
        restored.Log.Count.Should().Be(saved.Log.Count);
    }

    [Fact]
    public async Task TargetsTheSecondPrintingBeforeOnlyThatDelverTransforms()
    {
        GameFacade Position() => LiveTable.Create(new Seat(Hand: ["Snakeskin Veil"],
            Battlefield: ["Delver of Secrets", "Delver of Secrets", "Forest"],
            Library: [.. Enumerable.Repeat("Lightning Bolt", 30)], Wastes: 0), new Seat()).Facade;
        using var original = Position();
        var delvers = original.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.Name == "Delver of Secrets").ToArray();
        var veil = original.Alice.Zones.Hand.GetCards().Single();
        var cast = false;
        var saved = await Drive(original, p =>
        {
            if (p.ExpectedKinds.Contains(nameof(OrderTriggersCommand)))
                return new OrderTriggersCommand(p.TriggerOptions!.Select(t => t.TriggerId).ToArray());
            if (p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                return new ChooseTargetsCommand([delvers[1].InstanceId]);
            if (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)))
                return new ChooseYesNoCommand(original.Alice.Game!.Services.Stack.CurrentlyResolving is ITriggeredAbility a
                    && ReferenceEquals(a.Source, delvers[1]));
            if (p.LegalActions?.CastableCardIds.Contains(veil.InstanceId) == true && !cast && p.PlayerId == original.Alice.Id)
            {
                cast = true;
                return new CastSpellCommand(veil.InstanceId, [], null, null);
            }
            return Default(p);
        }, p => p.LegalActions is not null && delvers[1].MdfcState?.IsBackFace == true && delvers[0].MdfcState?.IsBackFace == false
            && original.Alice.Game!.Services.Stack.Count == 0 && cast);
        var key = saved.InstanceKeys![delvers[1].InstanceId];
        var target = saved.Log.Single(l => l.Command is ChooseTargetsCommand);
        target.Operands!.Single().Key.Should().Be(key);
        using var replay = await GameFacade.FromSnapshot(saved, Position);
        var board = replay.GetStateFor(replay.Bob.Id)!.Players[0].Battlefield.Cards;
        var front = board.Single(c => c.Name == "Delver of Secrets");
        var back = board.Single(c => c.Name == "Insectile Aberration");
        front.Keywords.Should().NotContain("Flying");
        front.FaceStatus!.UpFaceOrdinal.Should().Be(0);
        back.Counters!.Values.Sum().Should().Be(1);
        back.Keywords.Should().Contain("Flying");
        back.FaceStatus!.UpFaceOrdinal.Should().Be(1);
        back.InstanceId.Should().NotBe(delvers[1].InstanceId);
        replay.SaveSnapshot().InstanceKeys![back.InstanceId].Should().Be(key);
        replay.Log.Actions.Select(a => a.Command).OfType<ChooseTargetsCommand>().Single().TargetInstanceIds.Should().Equal(back.InstanceId);
        var next = replay.Seats.Single(seat => replay.RemoteAgentOf(seat.Id).HasPending);
        await replay.SubmitAsync(new PassPriorityCommand { PlayerId = next.Id });
    }

    [Fact]
    public async Task ReplaysAnUnlockUsingTheNewOfferId()
    {
        GameFacade Position() => LiveTable.Create(new Seat(Battlefield: ["Bottomless Pool // Locker Room", "Island"]), new Seat()).Facade;
        using var original = Position();
        UnlockDoorOptionDto? chosen = null;
        var saved = await Drive(original, p =>
        {
            if (chosen is null && p.LegalActions?.UnlockDoorOptions?.SingleOrDefault() is { } door)
            {
                chosen = door;
                return new UnlockDoorCommand(door.PermanentInstanceId, door.Id);
            }
            if (p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) return new ChooseTargetsCommand([]);
            return Default(p);
        }, p => chosen is not null && p.LegalActions is not null && original.Alice.Zones.Battlefield.GetCards().Any(c => c.Name == "Bottomless Pool"));
        using var replay = await GameFacade.FromSnapshot(saved, Position);
        var accepted = replay.Log.Actions.Single(a => a.Command is UnlockDoorCommand);
        ((UnlockDoorCommand)accepted.Command).OptionId.Should().NotBe(chosen!.Id);
        accepted.OfferedChoice!.Ordinal.Should().Be(0);
        replay.GetStateFor(replay.Bob.Id)!.Players[0].Battlefield.Cards.Single(c => c.Name == "Bottomless Pool")
            .FaceStatus!.UnlockedDoorOrdinals.Should().Equal(0);
    }

    private static GameCommand Default(PromptDto p) => p.ExpectedKinds.First() switch
    {
        nameof(MulliganCommand) => new MulliganCommand(true),
        nameof(ChooseManaCommand) => new ChooseManaCommand([]),
        nameof(DeclareAttackersCommand) => new DeclareAttackersCommand([]),
        nameof(DeclareBlockersCommand) => new DeclareBlockersCommand([]),
        _ when p.ExpectedKinds.Contains(nameof(PassPriorityCommand)) => new PassPriorityCommand(),
        _ => throw new InvalidOperationException(string.Join("/", p.ExpectedKinds)),
    };

    private static async Task<GameSnapshot> Drive(GameFacade facade, Func<PromptDto, GameCommand> answer, Func<PromptDto, bool> done, int startingSeat = 0)
    {
        var prompts = Channel.CreateUnbounded<PromptDto>();
        using var sub = facade.SubscribePrompts(p => prompts.Writer.TryWrite(p));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await facade.StartFullGameAsync(firstPlayerSlot: startingSeat, rng: new GameRandom(12), ct: timeout.Token);
            for (int i = 0; i < 250; i++)
            {
                var p = await prompts.Reader.ReadAsync(timeout.Token);
                if (done(p)) return facade.SaveSnapshot();
                await facade.SubmitAsync(answer(p) with { PlayerId = p.PlayerId }, timeout.Token);
            }
            throw new InvalidOperationException("Expected checkpoint was never reached.");
        }
        finally { await timeout.CancelAsync(); }
    }
}
