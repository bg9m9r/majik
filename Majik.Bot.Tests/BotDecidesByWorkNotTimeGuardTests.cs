using FluentAssertions;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #3849 — the bot a seat plays (the heuristic strategy, BotSeat's default)
/// decides by work, never by the clock, so the same seed plays the same game
/// in the client, the server and the gate, at any load. Only the MCTS search
/// (<c>Strategy="mcts"</c>, never a seat's default) reads a clock, and only for
/// a host that asks for a latency cap (<c>BotConfig.MaxMctsBudgetMs</c>; none by
/// default, see <c>SearchBudgetTests</c>). Any other clock read in Majik.Bot
/// fails here. The frozen baseline bots under
/// Frozen/ are kept as they were and are not seat bots.
/// </summary>
public sealed class BotDecidesByWorkNotTimeGuardTests
{
    private static readonly string[] ClockReads =
        { "Stopwatch", "ElapsedMilliseconds", "DateTime.Now", "DateTime.UtcNow", "Environment.TickCount" };

    /// <summary>Files allowed to read a clock, with the reason.</summary>
    private static readonly Dictionary<string, string> Allowed = new()
    {
        ["Majik.Bot/Search/Mcts.cs"] = "the MCTS strategy's opt-in latency cap (MctsConfig.MaxMillis, null by default)",
    };

    [Fact]
    public void OnlyTheMctsSearch_ReadsAClock()
    {
        var root = RepoRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "Majik.Bot"), "*.cs", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
            .Where(p => !p.StartsWith("Majik.Bot/Frozen/", StringComparison.Ordinal)
                        && !p.Contains("/obj/", StringComparison.Ordinal) && !p.Contains("/bin/", StringComparison.Ordinal))
            .Where(p => !Allowed.ContainsKey(p))
            .Where(p => File.ReadLines(Path.Combine(root, p))
                .Select(l => l.TrimStart())
                .Where(l => !l.StartsWith("//", StringComparison.Ordinal))
                .Any(l => ClockReads.Any(c => l.Contains(c, StringComparison.Ordinal))))
            .ToList();

        offenders.Should().BeEmpty("a bot decision bounded by time plays a different game under load; bound it by work instead");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
