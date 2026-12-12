using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>CR 611.3, 613.1f. A copiable static ability whose effect grants an ability to its own object.</summary>
internal sealed class ConditionalSelfGrant(IAbility ability, Func<Permanent, bool> condition, string keyword,
    string text, string? grantedText) : IAbility
{
    internal IAbility Ability { get; } = MarkChild(ability);
    internal string Keyword { get; } = keyword;
    internal string Text { get; } = text;
    internal string? GrantedText { get; } = grantedText;
    internal int? CopiedFlipFace { get; set; }
    internal Layers.Timestamp GainedAt { get; set; }

    private static IAbility MarkChild(IAbility child)
    {
        // A caller may retain the child after the whole copy effect has ended.
        // Its current bearer must still have it when it is used.
        if (child is ActivatedAbility activation) activation.RequiresAttachment = true;
        if (child is ManaAbility mana) mana.RequiresAttachment = true;
        if (child is TriggeredAbility trigger) trigger.GrantedByConditionalSelfGrant = true;
        return child;
    }

    // CR 113.6 and 702.178b. Explicit zone text in the granted ability also scopes the grant.
    internal bool WorksFrom(ZoneType zone) => Ability switch
    {
        IActivatedAbility activated => ActivationZone.WorksFrom(activated, zone),
        ITriggeredAbility triggered => triggered.ActiveZones.Contains(zone),
        Definitions.GraveyardCastPermissionDef.GraveyardCastPermission => zone == ZoneType.Graveyard,
        _ => zone == ZoneType.Battlefield,
    };

    internal DefinedStaticEffect EffectOn(Permanent source)
    {
        var grant = new AbilityGrant(GrantedAbility.Of(Ability, "a conditional ability")) { While = condition };
        var effect = AbilityEffects.HasWhile(source, ObjectFilter.Any, grant, this);
        effect.GainedAt = GainedAt;
        return effect;
    }

    internal void StartAsCopiedAbility()
    {
        if (Ability is ActivatedAbility activated) activated.StartAsCopiedAbility();
        if (Ability is TriggeredAbility triggered) triggered.StartAsCopiedAbility();
    }
}
