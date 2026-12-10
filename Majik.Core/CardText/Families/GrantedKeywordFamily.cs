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
        "islandwalk", "swampwalk", "forestwalk", "mountainwalk", "plainswalk",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly string[] Colors = ["white", "blue", "black", "red", "green"];

    /// <summary>The card types the protection rules read as a quality (CR 702.16a): "protection from artifacts".</summary>
    private static readonly string[] Types = ["creatures", "artifacts", "enchantments", "lands", "planeswalkers", "instants", "sorceries"];

    public string Id => "keyword.granted";

    public NodeKind Kind => NodeKind.Keyword;

    public Type NodeType => typeof(AbilityDef.Keyword);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 702.1", "CR 613.1f"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 702.1, 614.1: a keyword ability is granted by a continuous effect (CR 611.1), not an event; no replacement effect modifies it")],
    };

    public AbilityDef.Keyword? Read(Phrase phrase, IGrammar grammar)
    {
        var text = phrase.Text;
        var known = Plain.Contains(text)
            || text.StartsWith("protection from ", StringComparison.Ordinal) && (Colors.Contains(text["protection from ".Length..]) || Types.Contains(text["protection from ".Length..]));
        return known ? new AbilityDef.Keyword(SliceInfo.Sentence(text)) : null;
    }

    public string Render(AbilityDef.Keyword node, IRenderer renderer) => SliceInfo.Lower(node.Name);
}
