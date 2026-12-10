using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// The printed lines of a card of the card data (<see cref="PrintedLine"/>): line 0 for its characteristics, then each
/// line of its rules text (<see cref="LineSplitter"/>). The one place a card is cut into lines: the done records,
/// the ability catalog, the three-seat table, the families and the validation tables all number a card through it.
/// </summary>
public static class PrintedLines
{
    /// <summary>The printed lines of cards whose card data has no Oracle text (783 of the 784 multi-faced cards in the seed,
    /// #3537), one entry per line, from the printed card.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> PrintedFaces = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Wear // Tear"] =
        [
            "Wear: Destroy target artifact.",
            "Tear: Destroy target enchantment.",
            "Fuse",
        ],
    };

    /// <summary>Line 0, then the lines of the card's rules text (a multi-faced card whose row has none: those of each face
    /// in turn, each named by its face).</summary>
    public static IReadOnlyList<PrintedLine> Of(CardEntity card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var head = string.Join(" ", new[]
        {
            string.IsNullOrEmpty(card.ManaCost) ? "(no mana cost)" : card.ManaCost,
            card.TypeLine,
            card.Power is null ? null : $"{card.Power}/{card.Toughness}",
            card.Loyalty is null ? null : $"loyalty {card.Loyalty}",
        }.Where(s => s is not null));
        var lines = new List<PrintedLine> { new(0, head, LineSection.None, [new LinePart(head, LineSection.None)]) };

        if (PrintedFaces.TryGetValue(card.Name, out var printed))
        {
            lines.AddRange(printed.Select((text, i) => Printed(card, i + 1, text)));
        }
        else if (string.IsNullOrWhiteSpace(card.OracleText) && card.Faces.Count > 0)
        {
            foreach (var face in card.Faces)
                lines.AddRange(LineSplitter.Lines(face.OracleText, IsClass(face.TypeLine), face.Name, lines.Count));
        }
        else
        {
            lines.AddRange(LineSplitter.Lines(card.OracleText, IsClass(card.TypeLine)));
        }
        return lines;
    }

    // A line of the printed card that begins with a face's name ("Wear: Destroy target artifact.") is that face's.
    private static PrintedLine Printed(CardEntity card, int number, string text)
    {
        var face = card.Faces.FirstOrDefault(f => text.StartsWith(f.Name + ": ", StringComparison.Ordinal))?.Name;
        var body = face is null ? text : text[(face.Length + 2)..];
        return new PrintedLine(number, body, LineSection.None, [new LinePart(body, LineSection.None)], face);
    }

    private static bool IsClass(string? typeLine) => typeLine?.Contains("Class", StringComparison.Ordinal) == true;
}
