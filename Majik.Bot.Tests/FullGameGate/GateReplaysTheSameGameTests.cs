using System.Collections.Concurrent;
using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #3849 — a seed plays the same game whatever the machine's load: the same
/// games run one at a time and then on many more shards than cores give the
/// same winner, turns, event count and no-change counts. Before the bot's
/// attack search was bounded by work instead of a stopwatch, a loaded run
/// could skip the exact combat pass and play a different game (a new gate
/// signature at 16 shards that 4 shards never showed).
/// </summary>
[Trait("Category", "FullGameGate")]
[Collection(HandlerHookCollection.Name)]
public sealed class GateReplaysTheSameGameTests
{
    private const int MaxTurns = 30;
    private static readonly TimeSpan GameTimeout = HangGuard.Bound;

    /// <summary>Creature decks, where the combat search decides most turns.</summary>
    private static readonly string[] Decks = { "Burn", "Prowess", "BorosEnergy", "Rhinos", "DomainZoo", "Affinity" };

    [Fact]
    public async Task TheSameSeed_PlaysTheSameGame_AtOneShardAndUnderLoad()
    {
        var games = (from a in Decks from b in Decks where string.CompareOrdinal(a, b) < 0
                     from s in new[] { 0, 1 } select new GateGame(a, b, s)).ToList();

        var alone = await RunAsync(games, shards: 1);
        var loaded = await RunAsync(games, shards: Math.Max(16, 2 * Environment.ProcessorCount));

        loaded.Should().BeEquivalentTo(alone, "a seed's game must not depend on how busy the machine is");
    }

    private static async Task<Dictionary<string, string>> RunAsync(IReadOnlyList<GateGame> games, int shards)
    {
        var results = new ConcurrentDictionary<string, string>();
        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            await Parallel.ForEachAsync(games, new ParallelOptions { MaxDegreeOfParallelism = shards },
                async (game, _) =>
                {
                    var r = await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout);
                    var noChange = string.Join(",", r.NoChange.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => $"{kv.Key}={kv.Value}"));
                    var sigs = string.Join(",", r.Signatures.Keys.Order(StringComparer.Ordinal));
                    results[game.ToString()] = $"winner={r.Winner} turns={r.Turns} events={r.Events} nochange=[{noChange}] sigs=[{sigs}]";
                });
        }
        return new Dictionary<string, string>(results);
    }
}
