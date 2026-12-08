using System.Reflection;
using Majik.Bot.Decks;
using Majik.Bot.Decks.Commander;
using Majik.Core.Api.Tests.DeckCoverage;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards.Types;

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

    /// <summary>The printed lines of cards whose card data has no Oracle text
    /// (783 of the 784 multi-faced cards in the seed, #3537), one entry per line,
    /// from the printed card.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> PrintedFaces = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Wear // Tear"] = new[]
        {
            "Wear: Destroy target artifact.",
            "Tear: Destroy target enchantment.",
            "Fuse",
        },
    };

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

    /// <summary>A card's printed lines: 0 for its characteristics, then each
    /// Oracle paragraph (a keyword line is one line however many keywords it lists).</summary>
    public static IReadOnlyList<(int Line, string Text)> Lines(string card) =>
        Lines(Repo.GetByName(card) ?? throw new InvalidOperationException($"{card} is not in the card data."), card);

    /// <summary>The printed lines of a row of the card data (#4886: the
    /// lines of a card's done record).</summary>
    public static IReadOnlyList<(int Line, string Text)> Lines(CardEntity entity) => Lines(entity, entity.Name);

    private static IReadOnlyList<(int Line, string Text)> Lines(CardEntity entity, string card)
    {
        var head = string.Join(" ", new[]
        {
            string.IsNullOrEmpty(entity.ManaCost) ? "(no mana cost)" : entity.ManaCost,
            entity.TypeLine,
            entity.Power is null ? null : $"{entity.Power}/{entity.Toughness}",
            entity.Loyalty is null ? null : $"loyalty {entity.Loyalty}",
        }.Where(s => s is not null));
        var lines = new List<(int, string)> { (0, head) };
        if (PrintedFaces.TryGetValue(card, out var faces) || PrintedFaces.TryGetValue(entity.Name, out faces))
        {
            lines.AddRange(faces.Select((t, i) => (i + 1, t)));
            return lines;
        }
        if (string.IsNullOrWhiteSpace(entity.OracleText) && entity.Faces.Count > 0)
        {
            // A multi-faced card whose row has no text of its own: the lines
            // of each face in turn, each named by its face.
            foreach (var face in entity.Faces)
            {
                var faceTypes = TypeLineParser.Parse(face.TypeLine ?? "").Types;
                var faceSpell = faceTypes.Contains(CardType.Instant) || faceTypes.Contains(CardType.Sorcery);
                foreach (var text in OracleLines.Classify(face.OracleText, faceSpell).GroupBy(l => l.Number).Select(g => g.First().Text))
                    lines.Add((lines.Count, $"{face.Name}: {text}"));
            }
            return lines;
        }
        var types = TypeLineParser.Parse(entity.TypeLine).Types;
        var spell = types.Contains(CardType.Instant) || types.Contains(CardType.Sorcery);
        lines.AddRange(OracleLines.Classify(entity.OracleText, spell)
            .GroupBy(l => l.Number).Select(g => (g.Key, g.First().Text)));
        return lines;
    }

    /// <summary>Every <see cref="ValidatesAttribute"/> in this assembly, (card,
    /// line) to "Class.Method", and line 0 of every deck card that
    /// <see cref="CharacteristicsInAGameTests"/> proves (#4118): line 0 is
    /// generated from that proof's card list, never written by hand
    /// (<see cref="LineZeroIsClaimedOnlyByTheCharacteristicsProof"/>). And the
    /// lines a family proves (<see cref="Families.FamilyProofs"/>, #4888), each
    /// as its <c>family:</c> citation.</summary>
    public static ILookup<(string Card, int Line), string> Proofs() =>
        Attributed()
            .Concat(CharacteristicsInAGameTests.Claims().Select(c => ((c, 0), CharacteristicsInAGameTests.ProofName)))
            .Concat(Families.FamilyProofs.Claims())
            .ToLookup(x => x.Item1, x => x.Item2);

    /// <summary>The hand-written claims: every <see cref="ValidatesAttribute"/>.</summary>
    public static IEnumerable<((string Card, int Line), string Test)> Attributed() =>
        typeof(DeckValidation).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<ValidatesAttribute>().Select(a => (a, m)))
            .Select(x => ((x.a.Card, x.a.Line), $"{x.m.DeclaringType!.Name}.{x.m.Name}"));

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
