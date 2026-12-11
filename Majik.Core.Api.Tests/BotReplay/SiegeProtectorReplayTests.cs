using FluentAssertions;
using Majik.Core.Api.BotReplay;
using Majik.Core.Cards;
using Majik.Core.Game;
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

    [Fact]
    public async Task AStreamWithoutTheProtectorIsRefused()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.SetAgent(game.Alice, new ScriptedPlayerAgent([new BotDecisionRecord(0, BotDecisionKind.Priority, new PassPayload())]));

        var enter = async () => await game.EnterAsync(game.Alice, Gobakhan);

        await enter.Should().ThrowAsync<OutdatedBotStreamException>();
    }
}
