using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class MaskedTargetRecoveryTests
{
    private static GameFacade Position(bool manifest)
    {
        var alice = manifest ? new Seat(Library: ["Grizzly Bears", "Grizzly Bears", .. Enumerable.Repeat("Wastes", 12)], Wastes: 0)
            : new Seat(Battlefield: ["Grizzly Bears", "Grizzly Bears"], Wastes: 12);
        var game = LiveTable.Create(alice,
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"], Wastes: 12), new Seat(Wastes: 12)).Facade;
        if (manifest)
        {
            ManifestEffect.Resolve(game.Alice, game.Zones);
            ManifestEffect.Resolve(game.Alice, game.Zones);
            return game;
        }
        foreach (var creature in game.Alice.Zones.Battlefield.GetCards().Cast<Permanent>()) creature.MarkFaceDown();
        return game;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TargetsTheSameSetupSlotAfterItsSubmittedMaskHasExpired(bool manifest)
    {
        using var original = Position(manifest);
        var copies = original.Alice.Zones.Battlefield.GetCards()
            .Select(c => c is ManifestedCreature wrapper ? wrapper.UnderlyingCard : c).ToArray();
        var bolt = original.Bob.Zones.Hand.GetCards().Single();
        var seatEvents = original.Seats.ToDictionary(p => p.Id, _ => new ConcurrentQueue<string>());
        using var events = original.SubscribeEnvelopes(envelope =>
        {
            foreach (var viewer in original.Seats)
            {
                var delivered = envelope.PerPlayer?.GetValueOrDefault(viewer.Id) ?? envelope.Public;
                seatEvents[viewer.Id].Enqueue(JsonSerializer.Serialize(delivered, JsonSerializerOptions.Web));
            }
        });
        var prompts = Channel.CreateUnbounded<PromptDto>();
        using var sub = original.SubscribePrompts(p => prompts.Writer.TryWrite(p));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await original.StartFullGameAsync(rng: new GameRandom(19), ct: timeout.Token);
        Guid? oldMask = null;
        bool casting = false, afterDamage = false;
        while (!afterDamage)
        {
            var prompt = await prompts.Reader.ReadAsync(timeout.Token);
            GameCommand answer;
            if (prompt.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(true);
            else if (prompt.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                afterDamage = copies[1].Zone == ZoneType.Graveyard;
                if (!casting && prompt.PlayerId == original.Bob.Id)
                {
                    casting = true;
                    answer = new CastSpellCommand(bolt.InstanceId, [], null, null);
                }
                else answer = new PassPriorityCommand();
            }
            else if (prompt.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            {
                var board = original.GetStateFor(original.Bob.Id)!.Players[0].Battlefield.Cards;
                oldMask = board[1].InstanceId;
                oldMask.Should().NotBe(copies[1].InstanceId);
                prompt.Candidates!.Select(c => c.InstanceId).Should().Contain(oldMask.Value);
                foreach (var viewer in original.Seats.Skip(1))
                {
                    var concealed = original.GetStateFor(viewer.Id)!.Players[0].Battlefield.Cards;
                    concealed.Should().OnlyContain(c => c.IsFaceDown && c.FaceDownCard == null);
                    JsonSerializer.Serialize(concealed).Should().NotContain(copies[1].InstanceId.ToString());
                    string.Join('\n', seatEvents[viewer.Id]).Should().NotContain(copies[1].InstanceId.ToString());
                }
                answer = new ChooseTargetsCommand([oldMask.Value]);
            }
            else if (prompt.ExpectedKinds.Contains(nameof(ChooseManaCommand))) answer = new ChooseManaCommand([]);
            else throw new InvalidOperationException(string.Join("/", prompt.ExpectedKinds));
            await original.SubmitAsync(answer with { PlayerId = prompt.PlayerId }, timeout.Token);
        }
        var saved = original.SaveSnapshot();
        foreach (var stream in seatEvents.Values)
        {
            stream.Should().NotBeEmpty();
            string.Join('\n', stream).Should().NotContain("\"instanceKeys\"").And.NotContain("\"operands\"").And.NotContain("\"log\"");
        }
        var victim = saved.InstanceKeys![copies[1].InstanceId];
        saved.InstanceKeys.Should().NotContainKey(oldMask!.Value);
        var accepted = saved.Log.Single(l => l.Command is ChooseTargetsCommand);
        accepted.Operands!.Single().Should().BeEquivalentTo(new { Field = "TargetInstanceIds", Position = 0, Key = victim });
        using var replay = await GameFacade.FromSnapshot(saved, () => Position(manifest), ct: timeout.Token);
        var restored = replay.SaveSnapshot();
        restored.Log.Should().HaveCount(saved.Log.Count);
        restored.Log.Last().Command.Should().BeOfType<PassPriorityCommand>();
        var newlyOffered = ((ChooseTargetsCommand)restored.Log.Single(l => l.Command is ChooseTargetsCommand).Command).TargetInstanceIds.Single();
        newlyOffered.Should().NotBe(oldMask.Value);
        var killed = replay.Alice.Zones.Graveyard.GetCards().Single();
        killed.InstanceId.Should().NotBe(copies[1].InstanceId);
        restored.InstanceKeys![killed.InstanceId].Should().Be(victim);
        var survivor = replay.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single();
        survivor.IsFaceDown.Should().BeTrue();
        restored.InstanceKeys[survivor.Ref.CardId].Should().Be(saved.InstanceKeys[copies[0].InstanceId]);
        foreach (var viewer in replay.Seats)
        {
            var view = replay.GetStateFor(viewer.Id)!;
            if (viewer != replay.Alice) view.Players[0].Battlefield.Cards.Single().FaceDownCard.Should().BeNull();
            var wire = JsonSerializer.Serialize(view, JsonSerializerOptions.Web);
            wire.Should().NotContain("instanceKeys").And.NotContain("operands").And.NotContain("\"log\"");
        }
    }
}
