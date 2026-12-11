namespace Majik.Core.Definitions;

/// <summary>Which word an attachment's text uses for the permanent it is attached to: an Aura's "enchanted creature"
/// (CR 303.4), an Equipment's "equipped creature" (CR 301.5). The referent is the host even if the source changes subtype (CR 301.5f, 303.4m).</summary>
public enum Attachment
{
    Enchanted,
    Equipped,
}

public abstract partial record Affected
{
    /// <summary>"Enchanted creature", "equipped creature": the permanent the source is attached to as the effect resolves
    /// (CR 303.4, 301.5), and no other. The source's last-known information tells what it was attached to once it has left
    /// (CR 608.2h); a host that has left the battlefield is not affected (CR 608.2b, 400.7).</summary>
    public sealed record AttachedHost(Attachment Attachment) : Affected
    {
        // CR 303.4m names the attached object. CR 301.5f specifies an attached creature.
        internal override bool OnlyWhileACreature => Attachment == Definitions.Attachment.Equipped;

        internal override IReadOnlyList<object> Resolve(EffectContext context) =>
            context.SourceView.Status.CurrentHost is { Zone: Zones.ZoneType.Battlefield } host ? [host] : [];
    }
}
