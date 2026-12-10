using FluentAssertions;
using Majik.Core.Events;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Same-seed games are reproducible (issue 3546): the same deck pair and seed,
/// with the heuristic bot on both seats, produce the same game event for
/// event. These pairings diverged on most runs while cascade, Endurance and
/// Ral, Monsoon Mage drew from unseeded RNGs.
/// </summary>
[Trait("NotAGuard", "plays whole games twice; reflects only to print a difference")]
public class SameSeedReplayTests
{
    private static async Task<List<string>> Trace(GateGame game)
    {
        var trace = new List<string>();
        await FullGameGateRunner.RunAsync(game, maxTurns: 30, timeout: TimeSpan.FromMinutes(1), f =>
            f.EventBus.SubscribeAll(e => trace.Add(Describe(e))));
        return trace;
    }

    /// <summary>The event type plus the names of the cards and players it carries.</summary>
    private static string Describe(object e)
    {
        var parts = new List<string> { e.GetType().Name };
        foreach (var p in e.GetType().GetProperties())
        {
            var v = p.GetValue(e);
            var s = v switch
            {
                Majik.Core.Cards.ICard c => c.Name,
                Majik.Core.Players.Player pl => pl.Name,
                string or int or bool or Enum => v.ToString(),
                _ => null,
            };
            if (s != null && p.Name != "EventId") parts.Add($"{p.Name}={s}");
        }
        return string.Join("|", parts);
    }

    [Theory]
    [InlineData("BorosLandDestruction", "LivingEnd", 1)]
    [InlineData("AzoriusControl", "RubyStorm", 1)]
    [InlineData("GoryoVengeance", "LivingEnd", 1)]
    public async Task TheSameDeckPairAndSeed_PlayTheSameGame(string deckA, string deckB, int seed)
    {
        var game = new GateGame(deckA, deckB, seed);
        var first = await Trace(game);
        for (var run = 0; run < 3; run++)
        {
            var again = await Trace(game);
            var same = 0;
            while (same < Math.Min(first.Count, again.Count) && first[same] == again[same]) same++;
            same.Should().Be(first.Count, $"run {run + 2} of {game} must replay run 1 event for event " +
                $"(first difference at event {same}: {(same < first.Count ? first[same] : "<end>")} vs " +
                $"{(same < again.Count ? again[same] : "<end>")})");
            again.Count.Should().Be(first.Count);
        }
    }
}
