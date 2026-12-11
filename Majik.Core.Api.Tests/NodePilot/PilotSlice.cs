using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Api.Tests.Catalog;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// The node pilot's slice (step L11, <c>Majik-Gaming/majik#5382</c>): the pool's activated lines whose cost parts are each mana,
/// {T}, "Sacrifice this ...", "Sacrifice a/an/another ..." or "Discard a card", and whose one sentence is a power and toughness
/// change, a keyword grant, or both, "until end of turn", about any subject. It is cut by the shape of the line alone,
/// with no reader's vocabulary: a keyword, a subject or a symbol the readers do not know is a line the slice holds
/// and the grammar does not read. The line is seen with its card's own name and "this ..." as
/// <see cref="SelfReference.Mark"/> (the catalog's row has them the same way).
/// </summary>
public static partial class PilotSlice
{
    [GeneratedRegex(@"^(?<cost>[^:]+): (?<effect>[^:.]+\.)$")]
    private static partial Regex Activated();

    [GeneratedRegex(@"^(?:(?:\{[^{}]+\})+|\{T\}|Sacrifice (?:~|(?:an?|another) [^,:]+)|Discard a card)$")]
    private static partial Regex CostPart();

    [GeneratedRegex(@"^(?:[^.]+? gets? [+-][0-9X]+/[+-][0-9X]+(?: and gains? [^.]+?)?|[^.]+? gains? [^.]+?) until end of turn\.$")]
    private static partial Regex Effect();

    // The crude split's own reading of a row (L3, <see cref="NodeSplitter"/>): the cost parts it cut and the one effect it cut.
    [GeneratedRegex(@"^(?:(?:\{[MX]\})+|\{T\}|Sacrifice (?:~|(?:an?|another|this) .*)|<F> a <F>|Discard a <F>)$")]
    private static partial Regex CrudeCost();

    [GeneratedRegex(@"^[^.]*?\b(?:gets?|gains?) (?:[+-][NX]/[+-][NX](?: and gains? <KW>)?|<KW>) <DUR>$")]
    private static partial Regex CrudeEffect();

    /// <summary>The lines the crude split assigns to the slice (spec L3, 2.4; L11 criterion 1): an activated row it cuts into
    /// costs of the five kinds and one effect of the form "&lt;F&gt; gets +N/+N &lt;DUR&gt;", "&lt;F&gt; gains &lt;KW&gt; &lt;DUR&gt;" or both.</summary>
    public static bool IsCrudeSlice(string normalisedLine, IEnumerable<string> ownNames)
    {
        var row = RowNormaliser.Normalise(normalisedLine, ownNames);
        var nodes = NodeSplitter.Split(row, "activated").Where(n => n.Kind is "cost" or "effect").ToList();
        var costs = nodes.Where(n => n.Kind == "cost").ToList();
        var effects = nodes.Where(n => n.Kind == "effect").ToList();
        return costs.Count > 0 && costs.All(c => CrudeCost().IsMatch(c.Reading))
            && effects.Count == 1 && CrudeEffect().IsMatch(effects[0].Reading);
    }

    /// <summary>A pool line with the card it is on.</summary>
    public sealed record SliceLine(CardEntity Card, int Number, string Printed, string Normalised, bool Crude, bool HistoricalOnly = false,
        string? Face = null, LineSection Section = default, bool Frozen = false);

    public static bool IsSlice(string normalisedLine) =>
        Activated().Match(normalisedLine) is { Success: true } m
        && m.Groups["cost"].Value.Split(", ").All(part => CostPart().IsMatch(part))
        && Effect().IsMatch(m.Groups["effect"].Value);

    private static readonly Lazy<IReadOnlyList<SliceLine>> All = new(Cut);

    public static IReadOnlyList<SliceLine> Lines => All.Value;

    /// <summary>The lines the crude split assigns to the slice: the gate of criterion 1.</summary>
    public static IReadOnlyList<SliceLine> CrudeLines => [.. Lines.Where(l => l.Crude)];

    public static int Cards => Lines.Select(l => l.Card.Name).Distinct().Count();

    public static int DistinctLines => Lines.Select(l => l.Normalised).Distinct().Count();

    private static IReadOnlyList<SliceLine> Cut()
    {
        var lines = new List<SliceLine>();
        foreach (var card in AbilityCatalog.Pool())
        foreach (var printed in PrintedLines.Of(card))
        {
            if (printed.Number == 0 || printed.IsModal) continue;
            var normalised = SelfReference.Normalise(printed.Text, card);
            var names = new[] { card.Name }.Concat(card.Name.Split(" // ")).Concat(card.Faces.Select(f => f.Name)).ToList();
            var crude = IsCrudeSlice(printed.Text, names);
            if (IsSlice(normalised) || crude) lines.Add(new SliceLine(card, printed.Number, printed.Text, normalised, crude, Face: printed.Face, Section: printed.Section));
        }

        // The owner's fixed part-1 cohort (PR #5427, head 2984aeadb). Each row is the
        // output of that revision's PilotSlice.CrudeLines, before changes to the pool
        // and the catalog. Union by occurrence: errata and rotated cards stay visible.
        var archivedCards = new Lazy<Dictionary<string, CardEntity>>(() =>
        {
            using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "NodePilot", "part1-faces.json.gz"));
            using var json = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
            return System.Text.Json.JsonSerializer.Deserialize<CardEntity[]>(json, new System.Text.Json.JsonSerializerOptions
                { PropertyNameCaseInsensitive = true })!.ToDictionary(c => c.Name, StringComparer.Ordinal);
        });
        var byOccurrence = lines.ToDictionary(l => (l.Card.Name, l.Number, l.Printed));
        foreach (var row in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "NodePilot", "part1-lines.tsv")).Skip(1))
        {
            var fields = row.Split('\t');
            var number = int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture);
            var key = (fields[0], number, fields[3]);
            if (byOccurrence.TryGetValue(key, out var live))
            {
                byOccurrence[key] = live with { Crude = true, Frozen = true, Normalised = fields[4] };
                continue;
            }

            var historical = archivedCards.Value[fields[0]];
            var printed = PrintedLines.Of(historical).Single(p => p.Number == number && p.Text == fields[3]);
            byOccurrence.Add(key, new SliceLine(historical, number, printed.Text,
                fields[4], Crude: true, HistoricalOnly: true, Face: printed.Face, Section: printed.Section, Frozen: true));
        }

        return [.. byOccurrence.Values];
    }
}
