using Majik.Core.CardText;

namespace Majik.Core.Api.Tests.Families;

/// <summary>What a whole-line family reads: the line's parameters, as its done record cites them.</summary>
public sealed record LineReading(string Family, string Parameters);

/// <summary>
/// A <see cref="LineFamily"/> registered as a whole-line family (line-shape proof design 4.5): a node
/// family whose phrase is the line. It is on per-card games (<see cref="ProofForm.PerCardGames"/>):
/// its claims are exactly the <see cref="LineFamily"/>'s, and it has no render until step L9 moves
/// the reader into the engine. It is not "family proved" until step L16 gives it the six scenarios.
/// </summary>
public sealed class WholeLineFamily(LineFamily family) : INodeFamily<LineReading>
{
    public LineFamily Source => family;

    public string Id => $"line.{family.Name}";

    public NodeKind Kind => NodeKind.Ability;

    public Type NodeType => typeof(LineReading);

    public FamilyInfo Info { get; } = new()
    {
        Rules = [],
        Item = "Majik-Gaming/majik.project#124",
        Form = ProofForm.PerCardGames,
    };

    public LineReading? Read(Phrase phrase, IGrammar grammar) =>
        phrase.Card is { } card && family.Read(card, phrase.Text) is { } parameters ? new LineReading(family.Name, parameters) : null;

    public string Render(LineReading node, IRenderer renderer) =>
        throw new NotSupportedException("a whole-line family on per-card games has no render until step L9");

    /// <summary>The lines it claims, as a done record cites them: the <see cref="LineFamily"/>'s own.</summary>
    public IEnumerable<((string Card, int Line), string Citation)> Claims() => family.Claims();
}
