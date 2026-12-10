using System.Reflection;
using System.Text;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.CardText;
using Majik.TestSupport;
using Xunit.Sdk;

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

    /// <summary>Where the table lives: with the engine, which reads it
    /// (<see cref="ThreeSeatProofs"/>, #4817).</summary>
    public const string RepoPath = "Majik.Core/CardData/" + FileName;

    /// <summary>Where it was before the engine read it.</summary>
    public const string FormerRepoPath = "Majik.Core.Tests/Multiplayer/" + FileName;

    public sealed record Row(string Card, int Line, OpponentWordings Wording, string Text, IReadOnlyList<string> Tests)
    {
        public string Key => $"{Card}|{Line}";
    }

    /// <summary>Every claim in this assembly, by card, line and wording.</summary>
    public static ILookup<(string Card, int Line, OpponentWordings Wording), LineProofClaim> Proofs() =>
        typeof(ThreeSeatTable).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes().OfType<IThreeSeatProof>().Select(a => (a, m)))
            .ToLookup(x => (x.a.Card, x.a.Line, x.a.Wording),
                x => new LineProofClaim($"{x.m.DeclaringType!.Name}.{x.m.Name}", x.a.Modes, Method: x.m, Case: x.a as DataAttribute));

    public static IReadOnlyList<Row> Rows()
    {
        var proofs = Proofs();
        var replay = new ModalProofReplay();
        var cards = EmbeddedCardRepository.Shared;
        // Every card a game could play: the implemented ones, and the ones
        // built from their text alone that a test claims a line of (#4937).
        // The engine refuses at three seats what is not here (#4817). A
        // reversible printing ("Etali // Etali", #5004) is built and judged
        // as its card, so it has no rows of its own.
        return ImplementedCardNames.All
            .Concat(CardRecords.All.Keys.Where(static n => !EmbeddedCardRepository.HasFactory(n)))
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(cards.GetByName)
            .Where(c => c is not null)
            .DistinctBy(c => c!.Name, StringComparer.Ordinal) // a face name and the full name are one card
            .SelectMany(c =>
            {
                var lines = PrintedLines.Of(c!);
                return lines.Where(line => line.Number > 0)
                    .SelectMany(line => RowsOf(c!.Name, line, proofs, replay, lines));
            })
            .ToList();
    }

    internal static IEnumerable<Row> RowsOf(
        string card, PrintedLine line, ILookup<(string Card, int Line, OpponentWordings Wording), LineProofClaim> proofs,
        ModalProofReplay? replay = null, IReadOnlyList<PrintedLine>? lines = null)
    {
        var wordings = line.Parts.Aggregate(OpponentWordings.None, (set, part) => set | OpponentWording.Of(part.Text));
        return OpponentWording.All.Where(w => wordings.HasFlag(w))
            .Select(w =>
            {
                var claims = proofs[(card, line.Number, w)];
                var tests = ModalProofCoverage.TestsOf(card, line, claims, w);
                if (line.IsModal && replay is not null)
                {
                    foreach (var claim in claims) replay.Verify(card, lines!, line, claim, seats: 3);
                }
                return new Row(card, line.Number, w, line.Text, tests);
            });
    }

    /// <summary>The file's text: a fixed header, rows in a stable order and no
    /// totals, so two branches that prove different lines change different rows.</summary>
    public static string Text(IEnumerable<Row> rows)
    {
        var sb = new StringBuilder("card\tline\twording\tproved by\ttext\n");
        foreach (var r in rows)
        {
            var proved = r.Tests.Count == 0 ? "-" : string.Join(", ", r.Tests);
            sb.Append($"{r.Card}\t{r.Line}\t{OpponentWording.Name(r.Wording)}\t{proved}\t{r.Text.Replace('\t', ' ').Replace('\n', ' ')}\n");
        }
        return sb.ToString();
    }
}
