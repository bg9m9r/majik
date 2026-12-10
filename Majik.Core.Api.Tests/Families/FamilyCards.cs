using Majik.Core.CardData;
using Majik.Core.CardText;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// The cards the families of whole printed lines read (#5374, step L2 of the
/// line-shape proof design): every card with a definition, and every card of
/// the pool built from its text alone that a player's game builds, that no rule
/// but the done record refuses, and whose every rules line a family reads or a
/// test claims. Such a card is made of lines already proved, so its record can
/// be complete; a family claims a line of it only once a game has played the
/// line from the card as the engine builds it by name. A card another rule
/// refuses is left to that rule: it is listed (<see cref="Refused"/>), never
/// played here. A reversible printing is no card of its own: its record is the
/// card it prints twice.
/// </summary>
public static class FamilyCards
{
    private static readonly Lazy<Pool> Split = new(Divide);

    /// <summary>The cards the families read.</summary>
    public static IReadOnlyList<CardEntity> Rows() => Split.Value.Read;

    /// <summary>The pool cards built from text alone that another rule refuses
    /// (a card that does not build by name, a vanilla shell with rules text, a
    /// printed way to cast that is never offered, text the engine does not run),
    /// each with the reason that rule gives.</summary>
    public static IReadOnlyDictionary<string, string> Refused() => Split.Value.Refused;

    /// <summary>The cards built from text alone, no rule but the record refuses,
    /// that have a line no family reads and no test claims: what is left to do.</summary>
    public static IReadOnlyList<CardEntity> PartlyRead() => Split.Value.Partly;

    /// <summary>The cards of <see cref="Rows"/> with no rules text: line 0 is all there is to prove.</summary>
    public static IEnumerable<CardEntity> WithoutRulesText() => Rows().Where(r => Records.Lines(r).All(l => l.Line == 0));

    private static readonly Lazy<IReadOnlyList<(CardEntity Card, IReadOnlyList<PrintedLine> Lines)>> Printed = new(() =>
        [.. EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Select(card => (card, (IReadOnlyList<PrintedLine>)[.. PrintedLines.Of(card).Where(l => l.Number > 0)]))]);

    /// <summary>Every card of the pool with its printed lines (line 0 left out).</summary>
    public static IReadOnlyList<(CardEntity Card, IReadOnlyList<PrintedLine> Lines)> PoolLines() => Printed.Value;

    /// <summary>The numbers of the lines of a card that some family reads whole
    /// (a line of the printed lines, line 0 not counted), and its proof plays.</summary>
    public static IReadOnlySet<int> LinesRead(CardEntity row)
    {
        var read = new HashSet<int>();
        foreach (var line in PrintedLines.Of(row).Where(l => l.Number > 0))
        {
            if (FamilyRegistry.LineFamilies.Any(f => f.Reads(row, line.RecordText) && f.PlaysLine(row, line))) read.Add(line.Number);
        }
        return read;
    }

    private sealed record Pool(IReadOnlyList<CardEntity> Read, IReadOnlyDictionary<string, string> Refused, IReadOnlyList<CardEntity> Partly);

    private static Pool Divide()
    {
        // Building the pool reports a fault for each flashback cost the engine cannot pay;
        // that is no test's: the work runs where no test's flow can see it.
        using var _ = ExecutionContext.SuppressFlow();
        return Task.Run(() =>
        {
            var repo = EmbeddedCardRepository.Shared;
            var attributed = Records.Attributed().Select(a => a.Item1).ToHashSet();
            var read = new List<CardEntity>();
            var partly = new List<CardEntity>();
            var refused = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var chunk in repo.Search(null, implementedOnly: false, limit: int.MaxValue).Chunk(2000))
            {
                var why = Majik.Core.Api.CardPlayability.RefusedIn(chunk.Select(r => r.Name), repo)
                    .ToDictionary(r => r.Name, r => r.Reason, StringComparer.Ordinal);
                foreach (var row in chunk)
                {
                    // A reversible printing is built as the card it prints twice and judged by that card's record.
                    if (row.Layout == "reversible_card" && row.Faces.Count >= 2) continue;
                    if (EmbeddedCardRepository.HasFactory(row.Name)) read.Add(row);
                    // The done record is the rule these families feed: a card it alone refuses is read.
                    else if (why.GetValueOrDefault(row.Name) is { } reason && reason != CardImplementation.NotProved(row.Name)?.Reason)
                        refused[row.Name] = reason;
                    else
                    {
                        var lines = LinesRead(row);
                        if (Records.Lines(row).Where(l => l.Line > 0).All(l => lines.Contains(l.Line) || attributed.Contains((row.Name, l.Line)))) read.Add(row);
                        else partly.Add(row);
                    }
                }
            }
            return new Pool(read, refused, partly);
        }).GetAwaiter().GetResult();
    }
}
