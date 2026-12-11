using FluentAssertions;
using Majik.Core.Api.BotReplay;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.BotReplay;

/// <summary>CR 310.11a. A bot's protector is an answer to an entry question: it is
/// recorded with the stream's version and a replay makes the same game.</summary>
public sealed class SiegeProtectorReplayTests
{
    private const string Gobakhan = "Invasion of Gobakhan // Lightshield Array";

    [Fact]
    public async Task ARecordedProtectorIsReplayedIntoAFreshGame()
    {
        var script = new List<BotDecisionRecord>();
        Guid chosen;
        using (DeterministicIdScope.Push(new DeterministicIdSource(5506)))
        {
            using var live = new TestGame(carol: new(), dave: new());
            live.Script(live.Alice).QueueChoice(_ => [live.Carol]);
            live.SetAgent(live.Alice, new RecordingPlayerAgent(live.Script(live.Alice), record =>
            {
                script.Add(record);
                return Task.CompletedTask;
            }));
            var siege = (Battle)await live.EnterAsync(live.Alice, Gobakhan);
            chosen = siege.BattleProtectorId!.Value;
            chosen.Should().Be(live.Carol.Id);
        }

        var recorded = script.Should().ContainSingle().Subject;
        recorded.Kind.Should().Be(BotDecisionKind.Entry);
        recorded.Version.Should().Be(BotDecisionRecord.CurrentVersion);

        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(5506));
        using var replayed = new TestGame(carol: new(), dave: new());
        replayed.SetAgent(replayed.Alice, new ScriptedPlayerAgent(script));
        var again = (Battle)await replayed.EnterAsync(replayed.Alice, Gobakhan);

        again.BattleProtectorId.Should().Be(chosen);
    }

    // CR 310.11b. The defeat, the answer to the offer and the cast are replayed: the same
    // protector, the same object, and the same decision. The opponent sees only what is public.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordedDefeatAndItsCastDecisionAreReplayed(bool takes)
    {
        var script = new List<BotDecisionRecord>();
        (Guid Card, Guid? Protector, ZoneType Zone, string Name) recorded;
        using (DeterministicIdScope.Push(new DeterministicIdSource(5462)))
        {
            using var live = new TestGame(carol: new(), dave: new());
            live.Script(live.Alice).QueueChoice(_ => [live.Carol]);
            live.Script(live.Alice).QueueYesNo(takes);
            live.SetAgent(live.Alice, new RecordingPlayerAgent(live.Script(live.Alice), record =>
            {
                script.Add(record);
                return Task.CompletedTask;
            }));
            recorded = await DefeatAsync(live);
        }

        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(5462));
        using var replayed = new TestGame(carol: new(), dave: new());
        replayed.SetAgent(replayed.Alice, new ScriptedPlayerAgent(script));
        var again = await DefeatAsync(replayed);

        again.Should().Be(recorded);
        again.Zone.Should().Be(takes ? ZoneType.Battlefield : ZoneType.Exile);
        again.Name.Should().Be(takes ? "Lightshield Array" : "Invasion of Gobakhan");
    }

    private static async Task<(Guid Card, Guid? Protector, ZoneType Zone, string Name)> DefeatAsync(TestGame game)
    {
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var protector = siege.BattleProtectorId;
        var source = game.Place(game.Bob, new Creature("Damage source", "", 1, 1));
        using (game.Game.EnterScope()) DamageFunnel.Deal(siege, 3, source);
        await game.ResolveAsync();
        var seen = StateSnapshotter.SnapshotCard(siege, game.Bob);
        seen.Name.Should().Be(siege.Name);
        seen.BattleProtectorId.Should().BeNull("only a Battle on the battlefield has a protector");
        return (siege.InstanceId, protector, siege.Zone, siege.Name);
    }

    [Fact]
    public async Task AStreamWithoutTheProtectorIsRefused()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.SetAgent(game.Alice, new ScriptedPlayerAgent([new BotDecisionRecord(0, BotDecisionKind.Priority, new PassPayload())]));

        var enter = async () => await game.EnterAsync(game.Alice, Gobakhan);

        await enter.Should().ThrowAsync<OutdatedBotStreamException>();
    }
}
