using System.Collections.Frozen;
using Majik.Core.Layers;

namespace Majik.Core.CardText.Families;

/// <summary>One keyword an effect gives, as printed: "flying", "first strike", "swampwalk", "protection from red" (CR 702). Only
/// the words are read here; what the keyword does is its own family (a keyword with a number, or a choice, is not read).</summary>
public sealed class GrantedKeywordFamily : INodeFamily<AbilityDef.Keyword>
{
    private static readonly System.Collections.Frozen.FrozenSet<string> Plain = new[]
    {
        "flying", "first strike", "double strike", "deathtouch", "haste", "hexproof", "indestructible", "lifelink", "menace",
        "reach", "trample", "vigilance", "shroud", "fear", "intimidate", "defender", "shadow", "infect", "wither",
        "islandwalk", "swampwalk", "forestwalk", "mountainwalk", "plainswalk", "banding", "flanking",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly string[] ProtectionQualities = ["white", "blue", "black", "red", "green",
        "creatures", "artifacts", "enchantments", "lands", "planeswalkers", "instants", "sorceries"];

    public string Id => "keyword.granted";

    public NodeKind Kind => NodeKind.Keyword;

    public Type NodeType => typeof(AbilityDef.Keyword);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 702.1", "CR 613.1f"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
    };

    public AbilityDef.Keyword? Read(Phrase phrase, IGrammar grammar)
    {
        var text = phrase.Text;
        var known = Plain.Contains(text)
            || text.StartsWith("protection from ", StringComparison.Ordinal) && ProtectionQualities.Contains(text["protection from ".Length..]);
        return known ? new AbilityDef.Keyword(SliceInfo.Sentence(text)) : null;
    }

    public string Render(AbilityDef.Keyword node, IRenderer renderer) => SliceInfo.Lower(node.Name);
}
