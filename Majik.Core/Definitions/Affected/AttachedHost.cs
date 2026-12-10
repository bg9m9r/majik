using Majik.Core.Cards;

namespace Majik.Core.Definitions;

/// <summary>Which word an attachment's text uses for the permanent it is attached to: an Aura's "enchanted creature"
/// (CR 303.4), an Equipment's "equipped creature" (CR 301.5). The object is the same either way.</summary>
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
        internal override IReadOnlyList<object> Resolve(EffectContext context) =>
            context.Source is { } source && Is(source) && context.SourceView.Status.AttachedTo is { Zone: Zones.ZoneType.Battlefield } host ? [host] : [];

        /// <summary>An Aura enchants (CR 303.4) and an Equipment equips (CR 301.5): the word is the source's own kind of attachment.</summary>
        private bool Is(Permanent source) => CurrentTypes.HasSubtype(source, Attachment == Attachment.Enchanted ? Cards.Types.CardSubtype.Aura : Cards.Types.CardSubtype.Equipment);
    }
}
