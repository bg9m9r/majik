using System.Collections.Concurrent;
using System.Globalization;

namespace Majik.Core.CardData;

/// <summary>
/// #4817 (owner decision #4885, 2026-12-07) — a card whose printed text names
/// opponents is played in a game of three or more seats only when every such
/// line is proved in a real game at three seats (CR 102.2, 800.4). The proofs
/// are the rows of <c>three-seat-proofs.tsv</c> that name a test; the table is
/// generated from the card data and the three-seat tests
/// (<c>ThreeSeatTableTests</c>) and embedded here. A line the table does not
/// hold (a card with no definition) is not proved. Games of two seats are not
/// asked.
/// </summary>
public static class ThreeSeatProofs
{
    /// <summary>The number of seats from which the proof is asked for.</summary>
    public const int Seats = 3;

    /// <summary>The summary of the refusal, for a player.</summary>
    public const string Summary = "Not yet proved with three or more players.";

    internal const string ResourceName = "Majik.Core.CardData.three-seat-proofs.tsv";

    private static readonly Lazy<HashSet<(string Card, int Line, string Wording)>> Proved = new(Read);

    private static readonly ConcurrentDictionary<string, CardRefusal?> Refusals = new(StringComparer.Ordinal);

    /// <summary>
    /// The lines of <paramref name="card"/> that name opponents with a wording
    /// no three-seat test proves, each with only those wordings; empty when
    /// the card names no opponent or every such line is proved.
    /// </summary>
    public static IReadOnlyList<OpponentLine> UnprovedLines(CardEntity card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var proved = Proved.Value;
        var open = new List<OpponentLine>();
        foreach (var line in OpponentWording.Lines(card))
        {
            var unproved = OpponentWordings.None;
            foreach (var wording in OpponentWording.All)
            {
                if (line.Wordings.HasFlag(wording) && !proved.Contains((card.Name, line.Number, OpponentWording.Name(wording))))
                    unproved |= wording;
            }
            if (unproved != OpponentWordings.None) open.Add(line with { Wordings = unproved });
        }
        return open;
    }

    /// <summary>
    /// Why the card of this name is refused in a game of three or more seats;
    /// null when it names no opponent, when every line that does is proved at
    /// three seats, or when the name is no card of the pool (a token).
    /// </summary>
    public static CardRefusal? RefusalOf(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        return Refusals.GetOrAdd(name, static asked =>
        {
            if (EmbeddedCardRepository.Shared.GetByName(asked) is not { } row) return null;
            var open = UnprovedLines(row);
            if (open.Count == 0) return null;
            var first = open[0];
            var more = open.Count == 1 ? "" : $" and {open.Count - 1} more";
            return new CardRefusal(
                $"{row.Name} is not proved in a game of three or more players: \"{first.Text}\"{more} " +
                $"({string.Join(", ", OpponentWording.All.Where(w => first.Wordings.HasFlag(w)).Select(OpponentWording.Name))}) has no three-seat proof.",
                Summary);
        });
    }

    private static HashSet<(string Card, int Line, string Wording)> Read()
    {
        using var stream = typeof(ThreeSeatProofs).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded table {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        var proved = new HashSet<(string Card, int Line, string Wording)>();
        reader.ReadLine(); // card, line, wording, proved by, text
        while (reader.ReadLine() is { } row)
        {
            var cells = row.Split('\t');
            if (cells.Length < 4 || cells[3] == "-") continue;
            proved.Add((cells[0], int.Parse(cells[1], CultureInfo.InvariantCulture), cells[2]));
        }
        return proved;
    }
}
