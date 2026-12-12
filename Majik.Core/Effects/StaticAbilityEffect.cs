using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 611.3 — the continuous effect of a permanent's static ability ("as long
/// as", "equipped creature gets", lords, anthems, delirium and threshold
/// bonuses). Such an effect is not "created" and does not end when it stops
/// applying: CR 611.3a, it applies at any moment its source is on the
/// battlefield and any stated condition is true. <see cref="ContinuousEffect.IsActive"/>
/// says whether it applies now; <see cref="HasEnded"/> says whether it is over
/// for good, which is all <see cref="ContinuousEffectsService.Prune"/> drops.
///
/// <para>Effects of resolved spells and abilities (CR 611.2) stay on
/// <see cref="ContinuousEffect"/>: inactive there means over (the affected
/// object left, CR 400.7, or a "for as long as" duration lapsed, CR 611.2b).</para>
/// </summary>
public abstract class StaticAbilityEffect : ContinuousEffect
{
    private bool _sourceOnBattlefieldWhenRegistered;

    /// <summary>Rule 613.7a: the original stamp of the copy effect that gave this ability.</summary>
    internal Layers.Timestamp GainedAt { get; set; }

    /// <summary>The permanent whose static ability this is. Defaults to
    /// <see cref="ContinuousEffect.Source"/>; an effect that does not expose a
    /// <c>Source</c> overrides this instead.</summary>
    protected internal virtual Permanent? StaticSource => Source;

    /// <summary>Stamped by <see cref="ContinuousEffectsService.Register"/>.</summary>
    internal void NoteRegistered() =>
        _sourceOnBattlefieldWhenRegistered = StaticSource?.Zone == ZoneType.Battlefield;

    /// <summary>A restored static rule keeps the lifetime of its original registration.</summary>
    internal void CopyRegistrationLifetimeFrom(StaticAbilityEffect original) =>
        _sourceOnBattlefieldWhenRegistered = original._sourceOnBattlefieldWhenRegistered;

    /// <summary>
    /// Over for good only when its source object is gone:
    /// <list type="bullet">
    /// <item>source on the battlefield: never — a false condition only stops it
    /// applying for now (CR 611.3a; Dragon's Rage Channeler without delirium,
    /// unattached Equipment);</item>
    /// <item>a token source off the battlefield: yes, it has ceased to exist
    /// (CR 111.7, 704.5d);</item>
    /// <item>registered as its source entered and the source has left: yes —
    /// that object is gone (CR 400.7) and the card registers anew if it
    /// returns;</item>
    /// <item>registered with the card while it was not on the battlefield (built
    /// with the deck): no — it is the card's own static ability, and applies
    /// whenever the card is on the battlefield.</item>
    /// </list>
    /// </summary>
    public sealed override bool HasEnded()
    {
        if (IsActive()) return false;
        var source = StaticSource;
        if (source is null) return true;
        if (source.Zone == ZoneType.Battlefield) return false;
        if (source.IsToken) return true;
        return _sourceOnBattlefieldWhenRegistered;
    }
}
