using System.Text.RegularExpressions;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardText.Families;

/// <summary>
/// "You control three or more artifacts": the player controls at least that many of the permanents the noun
/// names (CR 109.5). The count is a word from two to twenty; the noun is the plural of a permanent noun.
/// </summary>
public sealed partial class YouControlAtLeastFamily : INodeFamily<ConditionDef.YouControlAtLeast>
{
    [GeneratedRegex(@"^You control (?<count>[a-z]+) or more (?<noun>[A-Za-z]+)s$")]
    private static partial Regex Printed();

    public string Id => "condition.you-control-at-least";

    public NodeKind Kind => NodeKind.Condition;

    public Type NodeType => typeof(ConditionDef.YouControlAtLeast);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 109.5", "CR 603.4", "CR 719.3a"],
        Item = "Majik-Gaming/majik#5540",
        Form = ProofForm.PerCardGames,
    };

    public ConditionDef.YouControlAtLeast? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var count = Array.IndexOf(KeywordActionLineFamily.Words, m.Groups["count"].Value);
        if (count < 2) return null;
        var noun = m.Groups["noun"].Value;
        return grammar.Read<ObjectFilter>(NodeKind.Filter, phrase with { Text = $"{SliceInfo.Article(noun)} {noun}" }) is { } filter
            ? new ConditionDef.YouControlAtLeast(count, filter)
            : null;
    }

    public string Render(ConditionDef.YouControlAtLeast node, IRenderer renderer)
    {
        var one = renderer.Render(NodeKind.Filter, node.Filter);
        return $"You control {KeywordActionLineFamily.Words[node.Count]} or more {one[(one.IndexOf(' ') + 1)..]}s";
    }
}
