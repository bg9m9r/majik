using System.Runtime.CompilerServices;
using System.Text;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>Why a <see cref="NoChangeAllowList"/> entry is tolerated.</summary>
public enum NoChangeCategory
{
    /// <summary>An engine or bot defect, tracked by <see cref="NoChangeEntry.Issue"/>.</summary>
    Defect,
    /// <summary>Changing nothing is correct play (a sweeper with no creatures in
    /// play, a discard spell that finds nothing, a "you may" the bot declines).</summary>
    LegitimateNoOp,
    /// <summary>Not yet diagnosed (#3661).</summary>
    Undiagnosed,
}

/// <summary>One allow-listed no-change signature: its category, the issue for a
/// defect (or #3661 when undiagnosed) and a short reason.</summary>
public sealed record NoChangeEntry(NoChangeCategory Category, int? Issue, string Reason)
{
    public override string ToString() => Issue is { } i ? $"{Category} #{i}: {Reason}" : $"{Category}: {Reason}";
}

/// <summary>
/// Writes <c>NoChangeAllowList.cs</c> from the signatures a gate run saw, keeping
/// the category and reason of every entry that is still seen. A new signature
/// is written as undiagnosed (#3661); one no longer seen is dropped. Used by
/// <see cref="FullGameGateTests"/> when <c>MAJIK_UPDATE_NOCHANGE_ALLOWLIST=1</c>.
/// </summary>
public static class NoChangeAllowListFile
{
    public const string UpdateVariable = "MAJIK_UPDATE_NOCHANGE_ALLOWLIST";

    public static bool UpdateRequested => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    public static string PathOnDisk => Path.Combine(Here(), "NoChangeAllowList.cs");

    public static void Write(IEnumerable<string> seen) => File.WriteAllText(PathOnDisk, Render(seen, NoChangeAllowList.Entries));

    public static string Render(IEnumerable<string> seen, IReadOnlyDictionary<string, NoChangeEntry> existing)
    {
        var sb = new StringBuilder();
        sb.Append("namespace Majik.Bot.Tests.FullGameGate;\n\n");
        sb.Append("/// <summary>\n");
        sb.Append("/// Signatures whose cast or activation changed nothing in a gate game\n");
        sb.Append("/// (<see cref=\"NoChangeDetector\"/>), each with a category and reason\n");
        sb.Append("/// (<see cref=\"NoChangeEntry\"/>). The gate fails on a signature not listed here\n");
        sb.Append("/// (a new card that does nothing when the bot uses it). A listed one that no\n");
        sb.Append("/// longer occurs warns while its item is open and fails as stale once it is\n");
        sb.Append("/// closed, locally and in CI alike; main pushes list it on one rolling item\n");
        sb.Append("/// (#4199, <see cref=\"GateAllowListPolicy\"/>).\n");
        sb.Append("///\n");
        sb.Append("/// <para>Regenerate it with one command (Release, as CI runs the gate):\n");
        sb.Append("/// <c>MAJIK_UPDATE_NOCHANGE_ALLOWLIST=1 dotnet test Majik.Bot.Tests -c Release --filter \"Category=FullGameGate\"</c>.\n");
        sb.Append("/// The gate then rewrites this file (<see cref=\"NoChangeAllowListFile\"/>):\n");
        sb.Append("/// entries still seen keep their category and reason, new ones are written as\n");
        sb.Append("/// <c>Undiagnosed()</c> (#3661) and ones no longer seen are dropped. Edit the\n");
        sb.Append("/// category and reason of new entries by hand afterwards.</para>\n");
        sb.Append("/// </summary>\n");
        sb.Append("public static class NoChangeAllowList\n{\n");
        sb.Append("    private static NoChangeEntry Defect(int issue, string reason) => new(NoChangeCategory.Defect, issue, reason);\n");
        sb.Append("    private static NoChangeEntry LegitimateNoOp(string reason) => new(NoChangeCategory.LegitimateNoOp, null, reason);\n");
        sb.Append("    private static NoChangeEntry Undiagnosed(string reason = \"not yet diagnosed\") => new(NoChangeCategory.Undiagnosed, 3661, reason);\n\n");
        sb.Append("    public static readonly IReadOnlyDictionary<string, NoChangeEntry> Entries = new Dictionary<string, NoChangeEntry>(StringComparer.Ordinal)\n    {\n");
        foreach (var key in seen.Distinct().OrderBy(k => k, StringComparer.Ordinal))
        {
            var e = existing.TryGetValue(key, out var x) ? x : null;
            var value = e switch
            {
                null or { Category: NoChangeCategory.Undiagnosed, Reason: "not yet diagnosed" } => "Undiagnosed()",
                { Category: NoChangeCategory.Undiagnosed } => $"Undiagnosed({Quote(e.Reason)})",
                { Category: NoChangeCategory.Defect } => $"Defect({e.Issue}, {Quote(e.Reason)})",
                _ => $"LegitimateNoOp({Quote(e.Reason)})",
            };
            sb.Append("        [").Append(Quote(key)).Append("] = ").Append(value).Append(",\n");
        }
        sb.Append("    };\n}\n");
        return sb.ToString();
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
