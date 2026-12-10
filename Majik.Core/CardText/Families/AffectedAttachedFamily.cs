using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>The permanent the card is attached to: "enchanted creature" on an Aura (CR 303.4), "equipped creature" on an
/// Equipment (CR 301.5). The word follows the card's own type, so an Aura that says "equipped" is no reading. The host is the one
/// it is attached to as the effect resolves, and what the source was attached to when it has left (CR 608.2h).</summary>
public sealed class AffectedAttachedFamily : INodeFamily<Affected.AttachedHost>
{
    public string Id => "affected.attached";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(Affected.AttachedHost);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 303.4", "CR 301.5", "CR 608.2h", "CR 611.2c"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions =
        [
            new ScenarioExclusion(Scenario.Replacement, "CR 611.1, 614.1: what an effect affects is a description of objects, not an event; no replacement effect applies to it"),
            new ScenarioExclusion(Scenario.Copy, "CR 707.2: a copy has the copiable values of what it copies, and what it is attached to is none of them (CR 301.5, 303.4); the node names no player and no controller word, so a copy's controller changes nothing it says"),
        ],
    };

    public Affected.AttachedHost? Read(Phrase phrase, IGrammar grammar)
    {
        var kind = SliceInfo.Lower(phrase.Text) switch
        {
            "enchanted creature" => Attachment.Enchanted,
            "equipped creature" => Attachment.Equipped,
            _ => (Attachment?)null,
        };
        if (kind is null) return null;
        var line = phrase.Card?.TypeLine ?? string.Empty;
        // The word is the attachment's own: an Aura enchants (CR 303.4), an Equipment equips (CR 301.5).
        var own = kind == Attachment.Enchanted ? nameof(CardSubtype.Aura) : nameof(CardSubtype.Equipment);
        return line.Contains(own, StringComparison.Ordinal) ? new Affected.AttachedHost(kind.Value) : null;
    }

    public string Render(Affected.AttachedHost node, IRenderer renderer) =>
        node.Attachment == Attachment.Enchanted ? "enchanted creature" : "equipped creature";
}
