using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>How strictly the gate treats an allow-list entry that no longer occurs.</summary>
public enum GateMode
{
    /// <summary>main, a scheduled run, a local run: a GONE entry fails, so the lists cannot rot.</summary>
    Strict,
    /// <summary>A pull request or the merge queue: a GONE entry whose item is still open warns (#4199).</summary>
    PullRequest,
}

/// <summary>An allow-list entry that no longer occurs: which list, its key, its item.</summary>
public sealed record GoneEntry(string List, string Key, int? Issue);

/// <summary>What fails the gate and what is only reported.</summary>
public sealed record AllowListVerdict(IReadOnlyList<string> Failures, IReadOnlyList<string> Warnings);

/// <summary>
/// #4199 — the gate's rule for both allow-lists (the GATE signature list in
/// <see cref="FullGameGateTests"/> and <see cref="NoChangeAllowList"/>).
/// Entries for open defects are reached only by particular seeded games, so a
/// change in bot play elsewhere makes them appear or disappear.
/// <list type="bullet">
/// <item>NEW (seen, not listed): fails, in every mode.</item>
/// <item>GONE (listed, not seen) on main or a scheduled run (<see cref="GateMode.Strict"/>):
/// fails, so someone removes the entry or confirms its item is fixed.</item>
/// <item>GONE on a pull request (<see cref="GateMode.PullRequest"/>): a warning while
/// its item is open, when it has no item (a legitimate no-op the games no longer
/// reach) or when the item's state cannot be read; a failure when its item is
/// closed (the defect is fixed: remove the entry in this pull request).</item>
/// </list>
/// </summary>
public static class GateAllowListPolicy
{
    /// <summary><c>pr</c> for a pull request or the merge queue (set by CI); anything else is strict.</summary>
    public const string ModeVariable = "MAJIK_GATE_MODE";

    /// <summary>A file the gate appends one line per warning to, for CI to annotate.</summary>
    public const string WarningsFileVariable = "MAJIK_GATE_WARNINGS";

    public static GateMode ModeFromEnvironment() => ModeFrom(Environment.GetEnvironmentVariable(ModeVariable));

    public static GateMode ModeFrom(string? value) =>
        string.Equals(value?.Trim(), "pr", StringComparison.OrdinalIgnoreCase) ? GateMode.PullRequest : GateMode.Strict;

    /// <param name="isOpen">An item's state: true open, false closed, null unknown. Asked only for GONE entries on a pull request.</param>
    public static AllowListVerdict Judge(IEnumerable<string> newEntries, IEnumerable<GoneEntry> gone, GateMode mode, Func<int, bool?> isOpen)
    {
        var failures = newEntries.Select(n => $"NEW {n}").ToList();
        var warnings = new List<string>();
        foreach (var g in gone.OrderBy(g => g.List, StringComparer.Ordinal).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var item = g.Issue is { } i ? $"#{i}" : "no item";
            if (mode == GateMode.Strict)
            {
                failures.Add($"GONE {g.List} {g.Key} ({item}): it no longer occurs; remove the entry, or confirm its item is fixed");
                continue;
            }
            switch (g.Issue is { } issue ? isOpen(issue) : null)
            {
                case false:
                    failures.Add($"GONE {g.List} {g.Key} ({item} is closed): the defect is fixed; remove the entry");
                    break;
                case true:
                    warnings.Add($"GONE {g.List} {g.Key} ({item} is open): not reached by this run's games; it fails on main until removed or reached again");
                    break;
                default:
                    warnings.Add($"GONE {g.List} {g.Key} ({(g.Issue is null ? "no item" : item + ", state unknown")}): not reached by this run's games; it fails on main until removed or reached again");
                    break;
            }
        }
        return new AllowListVerdict(failures, warnings);
    }

    /// <summary>
    /// Report warnings where a pull request shows them: the step summary
    /// (<c>GITHUB_STEP_SUMMARY</c>) and a file CI turns into annotations
    /// (<see cref="WarningsFileVariable"/>). Both are optional.
    /// </summary>
    public static void Publish(IReadOnlyList<string> warnings, string? summaryPath, string? warningsPath)
    {
        if (warnings.Count == 0) return;
        if (summaryPath is { Length: > 0 })
        {
            var sb = new StringBuilder();
            sb.Append("### Full-game gate: allow-list entries not reached (warning)\n\n");
            sb.Append("These entries did not occur in this run. Their items are open (or have none), so the pull request passes; on main they fail until removed or reached again (#4199).\n\n");
            foreach (var w in warnings) sb.Append("- ").Append(w).Append('\n');
            File.AppendAllText(summaryPath, sb.ToString());
        }
        if (warningsPath is { Length: > 0 })
            File.AppendAllLines(warningsPath, warnings);
    }
}

/// <summary>
/// Reads an item's state from GitHub (open or closed), for GONE entries on a
/// pull request. Uses <c>GITHUB_TOKEN</c> when set; any failure is "unknown".
/// </summary>
public static class GitHubIssueState
{
    private static readonly ConcurrentDictionary<int, bool?> Cache = new();
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("majik-full-game-gate");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        if (Environment.GetEnvironmentVariable("GITHUB_TOKEN") is { Length: > 0 } token)
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static string Repository =>
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") is { Length: > 0 } r ? r : "bg9m9r/majik";

    public static bool? IsOpen(int issue) => Cache.GetOrAdd(issue, static n =>
    {
        try
        {
            using var response = Http.GetAsync($"https://api.github.com/repos/{Repository}/issues/{n}").GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return doc.RootElement.TryGetProperty("state", out var s) ? s.GetString() == "open" : null;
        }
        catch (Exception) { return null; }
    });
}
