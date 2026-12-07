using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>How the gate treats an allow-list entry that no longer occurs.</summary>
public enum GateMode
{
    /// <summary>A local or verifier run (the default): a GONE entry fails, so whoever runs it sees it.</summary>
    Strict,
    /// <summary>CI (pull requests, the merge queue and main pushes): a GONE entry fails only when its item is closed (#4199).</summary>
    Ci,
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
/// <item>GONE (listed, not seen) in CI (<see cref="GateMode.Ci"/>: pull requests, the
/// merge queue and main pushes): a warning while its item is open, when it has
/// no item (a legitimate no-op the games no longer reach) or when the item's
/// state cannot be read; a failure when its item is closed (the defect is fixed:
/// remove the entry). Main pushes also keep one rolling item listing every GONE
/// entry (<see cref="WriteGone"/>, the CI job <c>gate-allow-list-item</c>), so
/// the lists do not go stale unseen.</item>
/// <item>GONE in a local or verifier run (<see cref="GateMode.Strict"/>, the default): fails.</item>
/// </list>
/// </summary>
public static class GateAllowListPolicy
{
    /// <summary><c>ci</c> (or <c>pr</c>) in CI; anything else, or unset, is strict.</summary>
    public const string ModeVariable = "MAJIK_GATE_MODE";

    /// <summary>A file the gate appends one line per warning to, for CI to annotate.</summary>
    public const string WarningsFileVariable = "MAJIK_GATE_WARNINGS";

    /// <summary>A file the gate writes every GONE entry to (one per line), for the rolling item on main.</summary>
    public const string GoneFileVariable = "MAJIK_GATE_GONE";

    public static GateMode ModeFromEnvironment() => ModeFrom(Environment.GetEnvironmentVariable(ModeVariable));

    public static GateMode ModeFrom(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "ci" or "pr" => GateMode.Ci,
        _ => GateMode.Strict,
    };

    /// <param name="isOpen">An item's state: true open, false closed, null unknown. Asked only for GONE entries in CI.</param>
    public static AllowListVerdict Judge(IEnumerable<string> newEntries, IEnumerable<GoneEntry> gone, GateMode mode, Func<int, bool?> isOpen)
    {
        var failures = newEntries.Select(n => $"NEW {n}").ToList();
        var warnings = new List<string>();
        foreach (var g in Ordered(gone))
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
                    warnings.Add($"GONE {g.List} {g.Key} ({item} is open): not reached by this run's games; listed on the rolling gate item until removed or reached again");
                    break;
                default:
                    warnings.Add($"GONE {g.List} {g.Key} ({(g.Issue is null ? "no item" : item + ", state unknown")}): not reached by this run's games; listed on the rolling gate item until removed or reached again");
                    break;
            }
        }
        return new AllowListVerdict(failures, warnings);
    }

    private static IEnumerable<GoneEntry> Ordered(IEnumerable<GoneEntry> gone) =>
        gone.OrderBy(g => g.List, StringComparer.Ordinal).ThenBy(g => g.Key, StringComparer.Ordinal);

    /// <summary>
    /// Every GONE entry, one line each (<c>list | key | item</c>), for the rolling item
    /// on main. The file is always written when a path is given, empty when nothing is
    /// gone, so the job can close the item.
    /// </summary>
    public static void WriteGone(IEnumerable<GoneEntry> gone, string? path)
    {
        if (path is not { Length: > 0 }) return;
        File.WriteAllLines(path, Ordered(gone).Select(g => $"{g.List} | {g.Key} | {(g.Issue is { } i ? $"#{i}" : "no item")}"));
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
            sb.Append("These entries did not occur in this run. Their items are open (or have none), so the run passes; main pushes list them on one rolling item until they are removed or reached again (#4199).\n\n");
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
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") is { Length: > 0 } r ? r : "Majik-Gaming-LLC/majik";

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
