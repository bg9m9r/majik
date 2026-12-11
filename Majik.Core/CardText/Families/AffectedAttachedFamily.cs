using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>The permanent the card is attached to: "enchanted creature" on an Aura (CR 303.4), "equipped creature" on an
/// Equipment (CR 301.5). The printed word identifies its host, including after a change of source subtype (CR 301.5f, 303.4m). The host is the one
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
        DependsOn = ["Majik-Gaming/majik#5459"],
        Exclusions =
        [
            new ScenarioExclusion(Scenario.Replacement, "CR 611.1, 614.1: what an effect affects is a description of objects, not an event; no replacement effect applies to it"),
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
        return kind is null ? null : new Affected.AttachedHost(kind.Value);
    }

    public string Render(Affected.AttachedHost node, IRenderer renderer) =>
        node.Attachment == Attachment.Enchanted ? "enchanted creature" : "equipped creature";
}
