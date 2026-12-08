using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Decisions;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4609 — the log of a game is its decisions, each with its answer
/// (<see cref="DecisionLog"/> on the game's channel,
/// <c>GameServices.Decisions</c>). Full games through <see cref="GameFacade"/>
/// with the client's bot on both seats: the same deck pair and seed write the
/// same log, decision for decision; every decision is for a seat of the game
/// and is answered by that seat (no fallback is taken); and the bot's search,
/// which plays thousands of copies of the game, writes nothing to it.
/// </summary>
public class SameSeedDecisionLogTests
{
    private sealed record Logged(IReadOnlyList<DecisionLogEntry> Entries, IReadOnlyList<string> Lines, int Asked, int Fallbacks);

    private static async Task<Logged> PlayAsync(GateGame game)
    {
        var log = new DecisionLog();
        GameFacade? facade = null;
        await FullGameGateRunner.RunAsync(game, maxTurns: 30, timeout: TimeSpan.FromMinutes(1), f =>
        {
            facade = f;
            log.Attach(f.Seats[0].Game!);
        });
        var channel = facade!.Seats[0].Game!.Services.Decisions;
        return new Logged(log.Entries, log.Lines, channel.Asked, channel.FallbacksTaken);
    }

    [Theory]
    [InlineData("Burn", "DomainZoo", 1)]
    [InlineData("AzoriusControl", "RubyStorm", 1)]
    public async Task TheSameDeckPairAndSeed_WriteTheSameDecisionLog(string deckA, string deckB, int seed)
    {
        var game = new GateGame(deckA, deckB, seed);

        var first = await PlayAsync(game);
        var again = await PlayAsync(game);

        first.Lines.Should().NotBeEmpty();
        var same = 0;
        while (same < Math.Min(first.Lines.Count, again.Lines.Count) && first.Lines[same] == again.Lines[same]) same++;
        same.Should().Be(first.Lines.Count, $"the second game of {game} must answer as the first did (first difference at " +
            $"decision {same}: {(same < first.Lines.Count ? first.Lines[same] : "<end>")} vs " +
            $"{(same < again.Lines.Count ? again.Lines[same] : "<end>")})");
        again.Lines.Count.Should().Be(first.Lines.Count);
    }

    [Fact]
    public async Task EveryDecisionOfAFullGame_IsForASeat_AnsweredByThatSeat_AndASimulatedCopyWritesNone()
    {
        var game = await PlayAsync(new GateGame("Burn", "DomainZoo", 1));

        game.Fallbacks.Should().Be(0, "a seated bot answers every decision it is asked");
        game.Entries.Should().OnlyContain(e => e.Origin == AnswerOrigin.Decider);
        game.Entries.Select(e => e.Decision.For.Name).Distinct().Should().HaveCount(2);
        // The bot's search plays copies of the game; a copy has its own
        // channel and no watcher, so the live log is exactly the live game's.
        game.Asked.Should().Be(game.Entries.Count);
        game.Entries.Select(e => e.Sequence).Should().Equal(Enumerable.Range(0, game.Entries.Count));

        // The game's own procedure is all there: the mulligan, priority, combat.
        var kinds = game.Entries.Select(e => e.Decision.GetType().Name).ToHashSet();
        kinds.Should().Contain([nameof(ChooseMulligan), nameof(ChoosePriorityAction), nameof(DeclareAttackers), nameof(Pay)]);
    }
}
