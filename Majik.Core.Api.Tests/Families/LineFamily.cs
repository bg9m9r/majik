using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the claims of one whole-line family of the engine
/// (<see cref="WholeLineFamily"/>, which reads a line whole or not at all):
/// the lines it reads over every card with a definition, the cards not
/// claimed yet, and the claims a done record cites (<c>family:name(parameters)</c>).
/// The family's test class plays every card of <see cref="PlayedCards"/> in a
/// real game; this type only finds the lines. The reader is the engine's.
/// </summary>
/// <param name="family">The whole-line family that reads the line.</param>
/// <param name="notYet">Cards whose line does not hold yet, each value
/// starting with its open item (<c>"#1234 reason"</c>). They are not claimed.</param>
public sealed class LineFamily(WholeLineFamily family, IReadOnlyDictionary<string, string> notYet)
{
    /// <summary>One line the family reads.</summary>
    public sealed record Found(string Card, int Line, string Text, string Parameters);

    private readonly Lazy<IReadOnlyList<Found>> _all = new(() => FamilyCards.Rows()
        // A card another rule refuses cannot be played: no game proves it.
        .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
        .SelectMany(row => Records.Lines(row)
            .Where(l => l.Line > 0)
            .Select(l => (l.Line, l.Text, Parameters: family.ParametersOf(row, l.Text)))
            .Where(l => l.Parameters is not null)
            .Select(l => new Found(row.Name, l.Line, l.Text, l.Parameters!)))
        .OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Line)
        .ToList());

    public string Name => family.Name;

    /// <summary>The engine's family: the reader and the render.</summary>
    public WholeLineFamily Engine => family;

    /// <summary>Whether the family reads this printed line of this card whole.</summary>
    public bool Reads(CardEntity row, string text) => family.ParametersOf(row, text) is not null;

    /// <summary>The parameters of the citation when <paramref name="line"/> of <paramref name="card"/> is
    /// wholly the family's, else null. A family that reads no card's kind takes no card.</summary>
    public string? Read(CardEntity? card, string line) => family.ParametersOf(card, line);

    public IReadOnlyDictionary<string, string> NotYet => notYet;

    /// <summary>Every line of a card with a definition that the family reads.</summary>
    public IReadOnlyList<Found> All => _all.Value;

    /// <summary>What a done record's line says.</summary>
    public string Citation(Found line) => family.Cite(new LineReading(family.Name, line.Parameters));

    /// <summary>The lines the family claims, as a done record cites them.</summary>
    public IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        All.Where(l => !notYet.ContainsKey(l.Card)).Select(l => ((l.Card, l.Line), Citation(l)));

    /// <summary>The cards the line proof plays: every card the family reads a
    /// line of, but the ones listed as not holding yet.</summary>
    public IReadOnlyList<string> PlayedCards =>
        All.Select(l => l.Card).Distinct().Where(c => !notYet.ContainsKey(c)).ToList();

    /// <summary>The family's lines on one card.</summary>
    public IReadOnlyList<Found> LinesOf(string card) => All.Where(l => l.Card == card).ToList();

    public TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var card in PlayedCards) data.Add(card);
        return data;
    }
}
