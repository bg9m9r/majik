using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// A whole-line family (line-shape proof design 4.5): a node family whose phrase is the printed line and whose node
/// is the whole ability. It reads a line wholly or not at all, renders a reading back as the line, and cites a
/// reading as a done record does (<c>family:name(parameters)</c>) and reads such a citation back.
/// <para>The families of this kind that exist today are proved by the per-card game of each card they claim
/// (<see cref="ProofForm.PerCardGames"/>); step L16 gives each the six scenarios. Their render is the independent
/// check of the reading (6.2): the line a reading renders to must be the printed line, so a reader cannot take
/// a line it does not carry every word of.</para>
/// </summary>
public abstract class WholeLineFamily : INodeFamily<LineReading>
{
    /// <summary>What a render writes for the card's own name; the printed line has the name (CR 201.4).</summary>
    public const string OwnName = SelfReference.Mark;

    private readonly string _name;

    /// <param name="name">The family's name in a citation.</param>
    /// <param name="rules">The Comprehensive Rules the line rests on.</param>
    protected WholeLineFamily(string name, params string[] rules) : this(name, [name], rules)
    {
    }

    /// <summary>A family whose citations name more than one family (the predefined tokens: <c>family:treasure(...)</c>,
    /// <c>family:food(...)</c>), as the done records of the lines it reads already do.</summary>
    /// <param name="name">The family's own name; its id is <c>line.{name}</c>.</param>
    /// <param name="citationNames">The names a citation of this family begins with.</param>
    /// <param name="rules">The Comprehensive Rules the line rests on.</param>
    protected WholeLineFamily(string name, IReadOnlyList<string> citationNames, string[] rules)
    {
        _name = name;
        CitationNames = citationNames;
        Info = new FamilyInfo
        {
            Rules = rules,
            Item = "Majik-Gaming/majik.project#124",
            Form = ProofForm.PerCardGames,
        };
    }

    public string Name => _name;

    /// <summary>The names a citation of this family begins with: its own name, unless it cites under others.</summary>
    public IReadOnlyList<string> CitationNames { get; }

    /// <summary>Whether this family reads no printed line of the pool yet: a family of a keyword action whose mechanism
    /// is proved and whose printed lines have no reader (connive). The reader guard holds it to that.</summary>
    public virtual bool ReadsNoLineYet => false;

    public string Id => $"line.{_name}";

    public NodeKind Kind => NodeKind.Ability;

    public Type NodeType => typeof(LineReading);

    public FamilyInfo Info { get; protected set; }

    /// <summary>The reading of a whole line, or null when the line is not this family's.</summary>
    protected abstract LineReading? ReadLine(string text, CardEntity? card);

    /// <summary>The line a reading prints as, with <see cref="OwnName"/> for the card's own name; null when the
    /// parameters are not ones the family reads. Written from the reading, never from the line it was read from.</summary>
    protected abstract string? PrintLine(LineReading reading);

    /// <summary>The word of the line the parameters leave out, for a card with no line to read it from; null for none.</summary>
    protected virtual string? SelfOf(CardEntity? card) => null;

    public LineReading? Read(Phrase phrase, IGrammar grammar) => ReadLine(phrase.Text, phrase.Card);

    /// <summary>The printed line with the card's own name, and "this &lt;its own type&gt;", written as <see cref="OwnName"/>, the way a
    /// node family reads it (<see cref="SelfReference.Normalise"/>): a whole-line family matches the mark, never the name.</summary>
    protected static string Normalised(string text, CardEntity card) => SelfReference.Normalise(text, card);

    /// <summary>The reading of <paramref name="text"/> on <paramref name="card"/>, or null.</summary>
    public LineReading? Read(CardEntity? card, string text) => ReadLine(text, card);

    /// <summary>The parameters of the citation when <paramref name="text"/> is wholly the family's, else null.</summary>
    public string? ParametersOf(CardEntity? card, string text) => ReadLine(text, card)?.Parameters;

    public string Render(LineReading node, IRenderer renderer) => TryRender(node)
        ?? throw new InvalidOperationException($"{Id} does not read the parameters '{node.Parameters}'.");

    /// <summary>The printed line of a reading, or null when it is not this family's.</summary>
    public string? TryRender(LineReading node) => node.Family == Name || CitationNames.Contains(node.Family) ? PrintLine(node) : null;

    /// <summary>What a done record's proof says of a reading.</summary>
    public virtual string Cite(LineReading node) => $"{CardRecords.FamilyProofPrefix}{node.Family}({node.Parameters})";

    /// <summary>The reading a citation stands for, as the card has it, or null when it is not a citation of this
    /// family or its parameters are ones the family does not read.</summary>
    public virtual LineReading? Uncite(string citation, CardEntity? card = null)
    {
        foreach (var name in CitationNames)
        {
            var head = $"{CardRecords.FamilyProofPrefix}{name}(";
            if (!citation.StartsWith(head, StringComparison.Ordinal) || !citation.EndsWith(')')) continue;
            var reading = new LineReading(name, citation[head.Length..^1], SelfOf(card));
            return PrintLine(reading) is null ? null : reading;
        }
        return null;
    }
}
