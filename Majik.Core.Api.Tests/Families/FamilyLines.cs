using System.Reflection;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// Marks the test class that plays the lines of one or more whole-line families (<see cref="WholeLineFamily"/>) in real
/// games, card by card. The class declares what the family's claims need besides the reader:
/// <list type="bullet">
/// <item><c>public static readonly IReadOnlyDictionary&lt;string, string&gt; NotYet</c> (required): cards whose line does not hold
/// yet, each value starting with its open item. They are not claimed.</item>
/// <item><c>static bool Plays(CardEntity card, PrintedLine line)</c> (optional): whether the proof plays this line of the card.
/// It also decides whether the line counts as read when a card is judged made of families (<see cref="FamilyCards"/>).</item>
/// <item><c>static bool Selects(CardEntity card)</c> (optional): whether the proof plays the card at all. Without it the proof
/// plays the cards of <see cref="FamilyCards.Rows"/>.</item>
/// </list>
/// The claims are found by <see cref="FamilyLines"/> from the readers; no class lists a card or a line.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class PlaysFamilyAttribute(params string[] families) : Attribute
{
    public IReadOnlyList<string> Families { get; } = families;
}

/// <summary>One line a whole-line family reads, of a card the family's proof plays.</summary>
/// <param name="Card">The card's name in the card data.</param>
/// <param name="Line">The line's number in the card's done record.</param>
/// <param name="Text">The line as a done record holds it.</param>
/// <param name="Reading">What the family reads it as.</param>
public sealed record FoundLine(string Card, int Line, string Text, LineReading Reading)
{
    /// <summary>The parameters of the citation.</summary>
    public string Parameters => Reading.Parameters;
}

/// <summary>
/// The claims of the whole-line families (majik.project#124, line-shape proof design 6.3): for each family the lines it
/// reads, over the cards its proof class plays (<see cref="PlaysFamilyAttribute"/>), the cards not claimed yet, and the
/// citations a done record holds. The family's test class plays every card of <see cref="PlayedCards"/> in a real game; the
/// reader is the engine's (<c>Majik.Core.CardText</c>), so this type only finds the lines. It is the one registry of claims.
/// </summary>
public static class FamilyLines
{
    private sealed record Play(
        IReadOnlyDictionary<string, string> NotYet, Func<CardEntity, PrintedLine, bool>? Line, Func<CardEntity, bool>? Card);

    private static readonly Lazy<IReadOnlyDictionary<string, Play>> Plays = new(() =>
    {
        var plays = new Dictionary<string, Play>(StringComparer.Ordinal);
        foreach (var type in typeof(FamilyLines).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<PlaysFamilyAttribute>() is not { } plays1) continue;
            const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var notYet = (IReadOnlyDictionary<string, string>)(type.GetField("NotYet", Static)?.GetValue(null)
                ?? throw new InvalidOperationException($"{type.Name} plays families and has no NotYet."));
            var line = type.GetMethod("Plays", Static, [typeof(CardEntity), typeof(PrintedLine)]);
            var card = type.GetMethod("Selects", Static, [typeof(CardEntity)]);
            var play = new Play(notYet,
                line is null ? null : (c, l) => (bool)line.Invoke(null, [c, l])!,
                card is null ? null : c => (bool)card.Invoke(null, [c])!);
            foreach (var family in plays1.Families)
                if (!plays.TryAdd(family, play)) throw new InvalidOperationException($"Two test classes play the family {family}.");
        }
        return plays;
    });

    private static readonly Dictionary<string, Lazy<IReadOnlyList<FoundLine>>> Found = new(StringComparer.Ordinal);

    private static Play PlayOf(WholeLineFamily family) =>
        Plays.Value.TryGetValue(family.Name, out var play) ? play
        : throw new InvalidOperationException($"No test class plays the family {family.Name} ([PlaysFamily]).");

    /// <summary>Whether the proof of <paramref name="family"/> plays this line of the card (every line, for a proof with no such rule).</summary>
    public static bool PlaysLine(this WholeLineFamily family, CardEntity card, PrintedLine line) =>
        !Plays.Value.TryGetValue(family.Name, out var play) || (play.Line?.Invoke(card, line) ?? true);

    /// <summary>Whether the family reads this printed line of this card whole.</summary>
    public static bool Reads(this WholeLineFamily family, CardEntity? card, string text) => family.ParametersOf(card, text) is not null;

    /// <summary>Cards whose line does not hold yet, each value starting with its open item.</summary>
    public static IReadOnlyDictionary<string, string> NotYet(this WholeLineFamily family) => PlayOf(family).NotYet;

    /// <summary>Every line of a card the proof plays that the family reads, no card refused by another rule.</summary>
    public static IReadOnlyList<FoundLine> All(this WholeLineFamily family)
    {
        Lazy<IReadOnlyList<FoundLine>> lazy;
        lock (Found) lazy = Found.TryGetValue(family.Name, out var l) ? l : Found[family.Name] = new(() => Find(family));
        return lazy.Value;
    }

    private static IReadOnlyList<FoundLine> Find(WholeLineFamily family)
    {
        var play = PlayOf(family);
        var rows = play.Card is null ? FamilyCards.Rows().Select(r => r.Name).ToHashSet(StringComparer.Ordinal) : null;
        var found = new List<FoundLine>();
        foreach (var (card, lines) in FamilyCards.PoolLines())
        {
            var read = lines.Where(l => family.Read(card, l.RecordText) is not null && (play.Line?.Invoke(card, l) ?? true)).ToList();
            if (read.Count == 0) continue;
            if (play.Card is not null ? !play.Card(card) : !rows!.Contains(card.Name)) continue;
            // A card another rule refuses cannot be played: no game proves it.
            if (!CardImplementation.IsImplementedInFull(card.Name, out _)) continue;
            found.AddRange(read.Select(l => new FoundLine(card.Name, l.Number, l.RecordText, family.Read(card, l.RecordText)!)));
        }
        return [.. found.OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Line)];
    }

    /// <summary>What a done record's line says.</summary>
    public static string Citation(this WholeLineFamily family, FoundLine line) => family.Cite(line.Reading);

    /// <summary>The lines the family claims, as a done record cites them.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims(this WholeLineFamily family) =>
        family.All().Where(l => !family.NotYet().ContainsKey(l.Card)).Select(l => ((l.Card, l.Line), family.Citation(l)));

    /// <summary>The cards the line proof plays: every card the family reads a line of, but the ones listed as not holding yet.</summary>
    public static IReadOnlyList<string> PlayedCards(this WholeLineFamily family) =>
        family.All().Select(l => l.Card).Distinct().Where(c => !family.NotYet().ContainsKey(c)).ToList();

    /// <summary>The family's lines on one card.</summary>
    public static IReadOnlyList<FoundLine> LinesOf(this WholeLineFamily family, string card) => family.All().Where(l => l.Card == card).ToList();

    public static TheoryData<string> Cards(this WholeLineFamily family)
    {
        var data = new TheoryData<string>();
        foreach (var card in family.PlayedCards()) data.Add(card);
        return data;
    }
}
