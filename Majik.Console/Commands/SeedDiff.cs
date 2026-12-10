using System.Globalization;
using System.Text;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Console.Commands;

/// <summary>
/// What a seed refresh changes. Cards are matched by Oracle id, so a renamed
/// card is one changed row and not a removal plus an addition. Rows of a seed
/// written before the id was stored are matched by name.
/// </summary>
internal sealed class SeedDiff
{
    internal sealed record Change(CardSeedRow Old, CardSeedRow New, string Field, string Before, string After, bool Implemented);

    private const string TextField = "oracle text";
    private const string LegalityField = "legality";
    private const string NameField = "name";

    public int OldCount { get; private init; }
    public int NewCount { get; private init; }
    public List<CardSeedRow> Added { get; } = [];
    public List<CardSeedRow> Removed { get; } = [];
    public List<Change> Changes { get; } = [];

    /// <summary>Multi-faced cards whose old row holds no face text to compare.</summary>
    public List<string> TextNotCompared { get; } = [];

    /// <summary>Cards whose old row holds no per-format legalities (a seed
    /// written before they were stored).</summary>
    public int LegalityNotCompared { get; private set; }

    private Func<string, bool> _implemented = _ => false;

    public string Summary =>
        $"diff: {OldCount} → {NewCount} cards; {Added.Count} added, {Removed.Count} removed, " +
        $"{Changes.Select(c => c.New).Distinct(ReferenceEqualityComparer.Instance).Count()} changed";

    /// <param name="isImplemented">Whether a card name has a card definition.</param>
    public static SeedDiff Compare(
        IReadOnlyList<CardSeedRow> oldRows,
        IReadOnlyList<CardSeedRow> newRows,
        Func<string, bool> isImplemented)
    {
        var diff = new SeedDiff
        {
            OldCount = oldRows.Count,
            NewCount = newRows.Count,
            _implemented = isImplemented,
        };

        var unmatchedOld = new HashSet<CardSeedRow>(oldRows, ReferenceEqualityComparer.Instance);
        var unmatchedNew = newRows.ToList();
        var pairs = new List<(CardSeedRow Old, CardSeedRow New)>();

        // Most exact first. One Oracle id can have two rows (a reversible
        // printing has its own name), so id plus name goes before id alone.
        Match(r => r.OracleId is null ? null : r.OracleId + "\n" + r.Name, (_, _) => true);
        Match(r => r.OracleId, (_, _) => true);
        Match(r => r.Name, (o, n) => o.OracleId is null || n.OracleId is null);

        void Match(Func<CardSeedRow, string?> key, Func<CardSeedRow, CardSeedRow, bool> allowed)
        {
            var byKey = oldRows
                .Where(r => unmatchedOld.Contains(r) && key(r) is not null)
                .ToLookup(r => key(r)!, StringComparer.Ordinal);
            unmatchedNew.RemoveAll(n =>
            {
                if (key(n) is not { } k) return false;
                var old = byKey[k].FirstOrDefault(o => unmatchedOld.Contains(o) && allowed(o, n));
                if (old is null) return false;
                unmatchedOld.Remove(old);
                pairs.Add((old, n));
                return true;
            });
        }

        diff.Added.AddRange(unmatchedNew.OrderBy(r => r.Name, StringComparer.Ordinal));
        diff.Removed.AddRange(unmatchedOld.OrderBy(r => r.Name, StringComparer.Ordinal));
        foreach (var (old, @new) in pairs.OrderBy(p => p.New.Name, StringComparer.Ordinal))
            diff.CompareCard(old, @new);
        return diff;
    }

    private void CompareCard(CardSeedRow old, CardSeedRow @new)
    {
        bool implemented = _implemented(@new.Name) || _implemented(old.Name);
        void Add(string field, string? before, string? after)
        {
            before ??= "";
            after ??= "";
            if (!string.Equals(before, after, StringComparison.Ordinal))
                Changes.Add(new Change(old, @new, field, before, after, implemented));
        }

        Add(NameField, old.Name, @new.Name);

        // Faces are compared face by face when both rows have them; the joined
        // fields of a double-faced card are mostly empty.
        bool byFace = old.Faces is not null && @new.Faces is not null;
        string? Value(CardSeedRow row, Func<CardSeedRow, string?> whole, Func<CardEntityFace, string?> face,
            string separator = " // ") =>
            byFace ? string.Join(separator, row.Faces!.Select(f => face(f) ?? "")) : whole(row);

        bool noOldText = !byFace && @new.Faces is not null && old.Faces is null && old.OracleText is null;
        if (noOldText)
            TextNotCompared.Add(@new.Name);
        else
            Add(TextField,
                Value(old, r => r.OracleText, f => f.OracleText, "\n//\n"),
                Value(@new, r => r.OracleText, f => f.OracleText, "\n//\n"));

        Add("type line", Value(old, r => r.TypeLine, f => f.TypeLine), Value(@new, r => r.TypeLine, f => f.TypeLine));
        Add("mana cost", Value(old, r => r.ManaCost, f => f.ManaCost), Value(@new, r => r.ManaCost, f => f.ManaCost));
        Add("power", Value(old, r => r.Power, f => f.Power), Value(@new, r => r.Power, f => f.Power));
        Add("toughness", Value(old, r => r.Toughness, f => f.Toughness), Value(@new, r => r.Toughness, f => f.Toughness));
        Add("loyalty",
            Value(old, r => Number(r.Loyalty), f => Number(f.Loyalty)),
            Value(@new, r => Number(r.Loyalty), f => Number(f.Loyalty)));
        // An old seed without a layout or legalities says nothing about them.
        if (old.Layout is not null) Add("layout", old.Layout, @new.Layout);
        // Only the formats a game can be played in: the others (penny, which
        // goes by price) change every season and nothing reads them.
        if (old.Legalities is null)
        {
            LegalityNotCompared++;
        }
        else
        {
            foreach (var format in Enum.GetValues<GameFormat>())
            {
                var key = format.Key();
                Add($"{LegalityField} ({key})",
                    old.Legalities.GetValueOrDefault(key, "not_legal"),
                    @new.Legalities?.GetValueOrDefault(key, "not_legal") ?? "not_legal");
            }
        }
    }

    private static bool IsLegality(Change change) =>
        change.Field.StartsWith(LegalityField, StringComparison.Ordinal);

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    // ----- Markdown -----

    public string ToMarkdown()
    {
        var md = new StringBuilder();
        md.Append("# Card seed diff\n\n");
        md.Append($"{OldCount} cards before, {NewCount} after. ");
        md.Append($"Added {Added.Count}, removed {Removed.Count}.\n");

        md.Append($"\n## Added ({Added.Count})\n");
        foreach (var set in Added
                     .GroupBy(r => r.FirstSet ?? "unknown", StringComparer.Ordinal)
                     .OrderBy(g => g.Min(r => r.FirstReleased), StringComparer.Ordinal)
                     .ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            md.Append($"\n### {set.Key} ({set.Min(r => r.FirstReleased) ?? "no date"}): {set.Count()}\n\n");
            foreach (var row in set) md.Append($"- {row.Name}\n");
        }

        md.Append($"\n## Removed ({Removed.Count})\n");
        if (Removed.Count > 0) md.Append('\n');
        foreach (var row in Removed) md.Append($"- {row.Name}\n");

        var texts = Changes.Where(c => c.Field == TextField).ToList();
        Texts("Changed Oracle text: implemented cards (re-check)", texts.Where(c => c.Implemented).ToList());
        Texts("Changed Oracle text: other cards", texts.Where(c => !c.Implemented).ToList());

        Table("Changed type line, mana cost, power, toughness, loyalty or layout",
            Changes.Where(c => c.Field is not (TextField or NameField) && !IsLegality(c)).ToList());
        Table("Changed legality", Changes.Where(IsLegality).ToList());
        if (LegalityNotCompared > 0)
            md.Append($"\nNot compared for {LegalityNotCompared} cards whose old row holds no per-format legalities.\n");
        Table("Renamed", Changes.Where(c => c.Field == NameField).ToList());

        if (TextNotCompared.Count > 0)
        {
            md.Append($"\n## Text not compared ({TextNotCompared.Count})\n\n");
            md.Append("Multi-faced cards whose old row holds no face text.\n\n");
            foreach (var name in TextNotCompared)
                md.Append($"- {name}{(_implemented(name) ? " (implemented)" : "")}\n");
        }

        return md.ToString();

        void Texts(string title, List<Change> changes)
        {
            md.Append($"\n## {title} ({changes.Count})\n");
            foreach (var c in changes)
                md.Append($"\n### {c.New.Name}\n\n```text\n{WordDiff(c.Before, c.After)}\n```\n");
        }

        void Table(string title, List<Change> changes)
        {
            md.Append($"\n## {title} ({changes.Count})\n");
            if (changes.Count == 0) return;
            md.Append("\n| Card | Implemented | Field | Before | After |\n| --- | --- | --- | --- | --- |\n");
            foreach (var c in changes)
                md.Append($"| {Cell(c.New.Name)} | {(c.Implemented ? "yes" : "no")} | {c.Field} | {Cell(c.Before)} | {Cell(c.After)} |\n");
        }

        static string Cell(string s) => s.Replace("|", "\\|").Replace("\n", " ");
    }

    /// <summary>Words removed as <c>[-…-]</c> and added as <c>{+…+}</c>; a
    /// line break counts as a word.</summary>
    internal static string WordDiff(string before, string after)
    {
        static string[] Words(string s) =>
            s.Replace("\r", "").Replace("\n", " \n ").Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var a = Words(before);
        var b = Words(after);

        // Longest common subsequence, filled from the end.
        var common = new int[a.Length + 1, b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--)
        for (int j = b.Length - 1; j >= 0; j--)
            common[i, j] = a[i] == b[j]
                ? common[i + 1, j + 1] + 1
                : Math.Max(common[i + 1, j], common[i, j + 1]);

        var output = new List<string>();
        var removed = new List<string>();
        var added = new List<string>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                Flush();
                output.Add(a[x]);
                x++;
                y++;
            }
            else if (y == b.Length || (x < a.Length && common[x + 1, y] >= common[x, y + 1]))
            {
                removed.Add(a[x++]);
            }
            else
            {
                added.Add(b[y++]);
            }
        }
        Flush();
        return string.Join(" ", output).Replace(" \n ", "\n");

        void Flush()
        {
            if (removed.Count > 0) output.Add($"[-{string.Join(" ", removed)}-]");
            if (added.Count > 0) output.Add($"{{+{string.Join(" ", added)}+}}");
            removed.Clear();
            added.Clear();
        }
    }

    // ----- TSV -----

    /// <summary>One line per added or removed card and per changed field.
    /// Line breaks inside a value are written as <c>\n</c>.</summary>
    public string ToTsv()
    {
        var tsv = new StringBuilder("change\tname\toracleId\tfirstSet\timplemented\tfield\tbefore\tafter\n");
        foreach (var r in Added) Line("added", r, _implemented(r.Name), "", "", "");
        foreach (var r in Removed) Line("removed", r, _implemented(r.Name), "", "", "");
        foreach (var c in Changes) Line("changed", c.New, c.Implemented, c.Field, c.Before, c.After);
        return tsv.ToString();

        void Line(string change, CardSeedRow row, bool implemented, string field, string before, string after) =>
            tsv.AppendJoin('\t', change, Value(row.Name), row.OracleId, row.FirstSet,
                    implemented ? "yes" : "no", field, Value(before), Value(after))
                .Append('\n');

        static string Value(string s) => s.Replace("\r", "").Replace("\n", "\\n").Replace('\t', ' ');
    }
}
