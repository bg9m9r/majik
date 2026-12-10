using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>An allow-list entry that no longer occurs: which list, its key, its item.</summary>
public sealed record GoneEntry(string List, string Key, int? Issue);

/// <summary>What fails the gate and what is only reported.</summary>
public sealed record AllowListVerdict(IReadOnlyList<string> Failures, IReadOnlyList<string> Warnings);

/// <summary>
/// #4199 — the gate's rule for both allow-lists (the GATE signature list in
/// <see cref="FullGameGateTests"/> and <see cref="NoChangeAllowList"/>), the same
/// locally and in CI (#5060). Entries for open defects are reached only by particular seeded games, so a
/// change in bot play elsewhere makes them appear or disappear.
/// <list type="bullet">
/// <item>NEW (seen, not listed): fails.</item>
/// <item>GONE (listed, not seen): a warning while its item is open, when it has
/// no item (a legitimate no-op the games no longer reach); a failure when its
/// item is closed (the entry is stale: remove it). When the item's state cannot
/// be read, CI fails (a pass would hide a stale entry) and a local run, which
/// may have no network, warns. Main pushes also keep one rolling item listing every GONE
/// entry (<see cref="WriteGone"/>, the CI job <c>gate-allow-list-item</c>), so
/// the lists do not go stale unseen.</item>
/// </list>
/// </summary>
public static class GateAllowListPolicy
{
    /// <summary>A file the gate appends one line per warning to, for CI to annotate.</summary>
    public const string WarningsFileVariable = "MAJIK_GATE_WARNINGS";

    /// <summary>A file the gate writes every GONE entry to (one per line), for the rolling item on main.</summary>
    public const string GoneFileVariable = "MAJIK_GATE_GONE";

    /// <param name="isOpen">An item's state: true open, false closed, null unknown. Asked only for GONE entries.</param>
    /// <param name="unreadableFails">True in CI (<see cref="GitHubIssueState.InCi"/>): an unknown state is a failure.</param>
    /// <param name="whyUnread">What went wrong reading an item, for the failure message.</param>
    public static AllowListVerdict Judge(IEnumerable<string> newEntries, IEnumerable<GoneEntry> gone, Func<int, bool?> isOpen,
        bool unreadableFails = false, Func<int, string?>? whyUnread = null)
    {
        var failures = newEntries.Select(n => $"NEW {n}").ToList();
        var warnings = new List<string>();
        foreach (var g in Ordered(gone))
        {
            var item = g.Issue is { } i ? $"#{i}" : "no item";
            switch (g.Issue is { } issue ? isOpen(issue) : null)
            {
                case false:
                    failures.Add($"STALE {g.List} {g.Key} ({item} is closed): a stale allow-list entry, not a new fault; it no longer occurs and its item is closed, so remove the entry");
                    break;
                case true:
                    warnings.Add($"GONE {g.List} {g.Key} ({item} is open): not reached by this run's games; listed on the rolling gate item until removed or reached again");
                    break;
                default:
                    if (g.Issue is { } unread && unreadableFails)
                        failures.Add($"UNREADABLE {g.List} {g.Key} ({item}): could not read the item's state from GitHub ({whyUnread?.Invoke(unread) ?? "no reason given"}), so the gate cannot tell whether the entry is stale; not a new fault: re-run the job");
                    else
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
/// Reads an item's state from GitHub (open or closed), for GONE entries and
/// refusal reasons. One request for each item, cached. Uses <c>GITHUB_TOKEN</c>
/// when set. A transient failure (network, 5xx, rate limit) is retried; when it
/// persists, GitHub is taken as unreachable and nothing more is asked, so an
/// outage cannot run the job into its time limit. A failure is "unknown".
/// </summary>
public sealed class GitHubIssueState
{
    private const int PageSize = 100;
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly string _repository;
    private readonly int _attempts;
    private readonly Action<TimeSpan> _wait;
    private readonly ConcurrentDictionary<int, Lazy<bool?>> _cache = new();
    private readonly ConcurrentDictionary<int, string> _problems = new();
    private volatile string? _unreachable;

    public GitHubIssueState(HttpMessageHandler handler, string repository, string? token, int attempts, Action<TimeSpan> wait)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("majik-full-game-gate");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        if (token is { Length: > 0 })
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _repository = repository;
        _attempts = attempts;
        _wait = wait;
    }

    /// <summary>True in a GitHub Actions job, where an item's state must be readable.</summary>
    public static bool InCi => Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";

    /// <summary>The run's reader. A local run asks once: offline, it should warn at once.</summary>
    public static GitHubIssueState Shared { get; } = new(
        new HttpClientHandler(),
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") is { Length: > 0 } r ? r : "Majik-Gaming/majik",
        Environment.GetEnvironmentVariable("GITHUB_TOKEN"),
        attempts: InCi ? 3 : 1,
        Thread.Sleep);

    public bool? IsOpen(int issue) => _cache.GetOrAdd(issue, n => new Lazy<bool?>(() => Read(n))).Value;

    /// <summary>Why <see cref="IsOpen"/> said "unknown" for an item.</summary>
    public string? ProblemWith(int issue) => _problems.GetValueOrDefault(issue);

    /// <summary>
    /// Learns every open item in one listing (a request for each hundred), for a
    /// caller with many items: the CI token has 1,000 requests an hour for the
    /// whole repository. An item not listed is still asked for by itself.
    /// </summary>
    public void ReadOpenItems()
    {
        for (var page = 1; ; page++)
        {
            if (Get($"issues?state=open&per_page={PageSize}&page={page}", out _) is not { } body) return;
            using var doc = JsonDocument.Parse(body);
            foreach (var item in doc.RootElement.EnumerateArray())
                _cache[item.GetProperty("number").GetInt32()] = new Lazy<bool?>(() => true);
            if (doc.RootElement.GetArrayLength() < PageSize) return;
        }
    }

    private bool? Read(int issue)
    {
        if (Get($"issues/{issue}", out var problem) is { } body)
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("state", out var s)) return s.GetString() == "open";
            problem = "the answer has no state";
        }
        _problems[issue] = problem ?? "unknown";
        return null;
    }

    /// <summary>The body of a successful answer, or null with <paramref name="problem"/>.</summary>
    private string? Get(string path, out string? problem)
    {
        problem = _unreachable;
        if (problem is not null) return null;
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan? retryAfter = null;
            var usedUp = false;
            try
            {
                using var response = _http.GetAsync($"https://api.github.com/repos/{_repository}/{path}").GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (response.IsSuccessStatusCode)
                {
                    // An error page served as success is a transient fault too.
                    using var parsed = JsonDocument.Parse(body);
                    problem = null;
                    return body;
                }
                var code = (int)response.StatusCode;
                problem = $"HTTP {code} {response.ReasonPhrase}";
                // 401, 404 and the like are about this request: asking again changes nothing.
                if (code is < 500 and not 403 and not 429) return null;
                retryAfter = response.Headers.RetryAfter?.Delta;
                usedUp = response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0";
                if (usedUp) problem += ", the hour's rate limit is used up";
            }
            catch (Exception e) { problem = $"{e.GetType().Name}: {e.Message}"; }

            if (usedUp || attempt >= _attempts)
            {
                _unreachable = problem;
                return null;
            }
            _wait(retryAfter is { } after && after <= LongestWait ? after : TimeSpan.FromSeconds(3 * attempt));
        }
    }
}
