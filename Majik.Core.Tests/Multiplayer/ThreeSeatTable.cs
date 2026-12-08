using System.Reflection;
using System.Text;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// The three-seat table (#4812, part of #4782): one row per wording of every
/// printed line of an implemented card that names opponents, the defending
/// player or each player, with the tests that prove it at three seats. Built
/// from the card data, the implemented names and the proof attributes; nothing
/// in it is written by hand.
/// </summary>
public static class ThreeSeatTable
{
    public const string FileName = "three-seat-proofs.tsv";

    public sealed record Row(string Card, int Line, OpponentWordings Wording, string Text, IReadOnlyList<string> Tests)
    {
        public string Key => $"{Card}|{Line}";
    }

    /// <summary>Every claim in this assembly, (card, line, wording) to "Class.Method".</summary>
    public static ILookup<(string Card, int Line, OpponentWordings Wording), string> Proofs() =>
        typeof(ThreeSeatTable).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes().OfType<IThreeSeatProof>().Select(a => (a, m)))
            .ToLookup(x => (x.a.Card, x.a.Line, x.a.Wording), x => $"{x.m.DeclaringType!.Name}.{x.m.Name}");

    public static IReadOnlyList<Row> Rows()
    {
        var proofs = Proofs();
        var cards = EmbeddedCardRepository.Shared;
        return ImplementedCardNames.All
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(cards.GetByName)
            .Where(c => c is not null)
            .DistinctBy(c => c!.Name, StringComparer.Ordinal) // a face name and the full name are one card
            .SelectMany(c => OpponentWording.Lines(c!).SelectMany(l => OpponentWording.All
                .Where(w => l.Wordings.HasFlag(w))
                .Select(w => new Row(c!.Name, l.Number, w, l.Text,
                    proofs[(c.Name, l.Number, w)].Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList()))))
            .ToList();
    }

    /// <summary>The file's text: a fixed header, rows in a stable order and no
    /// totals, so two branches that prove different lines change different rows.</summary>
    public static string Text(IEnumerable<Row> rows)
    {
        var sb = new StringBuilder("card\tline\twording\tproved by\ttext\n");
        foreach (var r in rows)
        {
            var proved = r.Tests.Count == 0 ? "-" : string.Join(", ", r.Tests);
            sb.Append($"{r.Card}\t{r.Line}\t{OpponentWording.Name(r.Wording)}\t{proved}\t{r.Text.Replace('\t', ' ')}\n");
        }
        return sb.ToString();
    }
}
