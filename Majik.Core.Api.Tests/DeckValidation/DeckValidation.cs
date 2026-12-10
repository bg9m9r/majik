using System.Reflection;
using Majik.Bot.Decks;
using Majik.Bot.Decks.Commander;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// The validation table for the decks the first playable build requires
/// (#3825 Yawgmoth, #3827 Burn): one row per printed line of every card in
/// the deck, main deck and sideboard, naming the real-game tests that prove
/// it (<see cref="ValidatesAttribute"/>). One harness and one table format
/// for every validated deck.
/// </summary>
public static class DeckValidation
{
    /// <summary>The validated decks: 60-card lists by their names in
    /// <see cref="BotDeckCatalog"/>, then the bot's Commander decks
    /// (<see cref="BotCommanderDeckCatalog"/>, majik.project#124).</summary>
    public static readonly string[] Decks = { "Burn", "Yawg", "EldraziTron", "AureliaAggro", "TasigurValue" };

    public sealed record Row(string Deck, string Card, int Line, string Text, IReadOnlyList<string> Tests);

    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>The deck's distinct cards: the main deck, then the sideboard's
    /// cards that are not in the main deck, each sorted by name.</summary>
    public static IReadOnlyList<string> Cards(string deck) =>
        BotCommanderDeckCatalog.All.FirstOrDefault(d => d.Name == deck) is { } commander
            // A Commander deck has no sideboard (CR 903.5): its commander, then the 99 by name.
            ? commander.DistinctCards
            : BotDeckCatalog.Get(deck).Distinct().OrderBy(c => c, StringComparer.Ordinal)
                .Concat(BotDeckCatalog.GetSideboard(deck).Distinct().OrderBy(c => c, StringComparer.Ordinal))
                .Distinct().ToList();

    /// <summary>A card's printed lines as the one splitter gives them (<see cref="PrintedLines"/>): 0 for its
    /// characteristics, then each Oracle paragraph, a modal one with its header and modes as one line.</summary>
    public static IReadOnlyList<(int Line, string Text)> Lines(string card) =>
        Lines(Repo.GetByName(card) ?? throw new InvalidOperationException($"{card} is not in the card data."));

    /// <summary>The printed lines of a row of the card data (#4886: the
    /// lines of a card's done record).</summary>
    public static IReadOnlyList<(int Line, string Text)> Lines(CardEntity entity) =>
        [.. PrintedLines.Of(entity).Select(l => (l.Number, l.RecordText))];

    /// <summary>Every <see cref="ValidatesAttribute"/> in this assembly, (card,
    /// line) to "Class.Method", and line 0 of every deck card that
    /// <see cref="CharacteristicsInAGameTests"/> proves (#4118): line 0 is
    /// generated from that proof's card list, never written by hand
    /// (<see cref="LineZeroIsClaimedOnlyByTheCharacteristicsProof"/>). And the
    /// lines a family proves (<see cref="Families.FamilyRegistry"/>, #4888), each
    /// as its <c>family:</c> citation.</summary>
    public static ILookup<(string Card, int Line), string> Proofs() =>
        CheckClaims(Attributed()
            .Concat(CharacteristicsInAGameTests.Claims().Select(c => ((c, 0), new LineProofClaim(CharacteristicsInAGameTests.ProofName, []))))
            .Concat(Families.FamilyRegistry.Claims().Select(c => (c.Item1, new LineProofClaim(c.Citation, [])))),
            new ModalProofReplay());

    internal static ILookup<(string Card, int Line), string> CheckClaims(
        IEnumerable<((string Card, int Line) Key, LineProofClaim Claim)> claims, ModalProofReplay? replay = null)
    {
        var checkedClaims = new List<((string Card, int Line) Key, string Test)>();
        foreach (var card in claims.GroupBy(c => c.Key.Card, StringComparer.Ordinal))
        {
            var row = Repo.GetByName(card.Key) ?? throw new InvalidOperationException($"{card.Key} is not in the card data.");
            var lines = PrintedLines.Of(row);
            foreach (var line in card.GroupBy(c => c.Key.Line))
            {
                var printed = lines.SingleOrDefault(l => l.Number == line.Key)
                    ?? throw new InvalidOperationException($"{card.Key} has no printed line {line.Key}.");
                var lineClaims = line.Select(c => c.Claim).ToArray();
                var tests = ModalProofCoverage.TestsOf(card.Key, printed, lineClaims);
                if (printed.IsModal && replay is not null)
                {
                    foreach (var claim in lineClaims) replay.Verify(card.Key, lines, printed, claim);
                }
                checkedClaims.AddRange(tests.Select(test => ((card.Key, line.Key), test)));
            }
        }
        return checkedClaims.ToLookup(c => c.Key, c => c.Test);
    }

    /// <summary>The hand-written claims: every <see cref="ValidatesAttribute"/>.</summary>
    public static IEnumerable<((string Card, int Line), LineProofClaim Claim)> Attributed() =>
        typeof(DeckValidation).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<ValidatesAttribute>().Select(a => (a, m)))
            .Select(x => ((x.a.Card, x.a.Line), new LineProofClaim(
                $"{x.m.DeclaringType!.Name}.{x.m.Name}", x.a.Modes, x.a.IsRestrictionCheck, x.m)));

    public static IReadOnlyList<Row> Rows(string deck)
    {
        var proofs = Proofs();
        return Cards(deck).SelectMany(card => Lines(card).Select(l =>
                new Row(deck, card, l.Line, l.Text,
                    proofs[(card, l.Line)].Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList())))
            .ToList();
    }

    public static string Table(string deck)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("card\tline\tproved by\ttext\n");
        foreach (var r in Rows(deck))
        {
            var proved = r.Tests.Count == 0 ? "-" : string.Join(", ", r.Tests);
            sb.Append($"{r.Card}\t{r.Line}\t{proved}\t{r.Text.Replace('\n', ' ').Replace('\t', ' ')}\n");
        }
        return sb.ToString();
    }
}
