namespace Majik.Core.Effects;

/// <summary>
/// #3892 — CR 702.16e: all damage that would be dealt to a permanent or a
/// player with protection by a source with the quality is prevented. One
/// standing rule effect that every <see cref="ReplacementBus"/> applies to
/// each <see cref="DamageIntent"/> (combat and noncombat alike), asking the one
/// predicate <see cref="Rules.Protection.IsProtectedFrom"/>. It prevents all of
/// that damage in the event (not "the next N"), and, being a prevention
/// (<see cref="IDamagePrevention"/>), it is skipped where damage can't be
/// prevented (CR 615.12). Damage assignment is unaffected (CR 510.1; trample
/// still assigns lethal to a protected blocker), and prevented damage is not
/// dealt, so lifelink, infect and deathtouch do nothing with it (CR 615.5).
/// </summary>
public sealed class ProtectionDamagePrevention : IDamagePrevention
{
    /// <summary>The one instance every bus applies.</summary>
    public static ProtectionDamagePrevention Instance { get; } = new();

    private ProtectionDamagePrevention() { }

    public bool OneShot => false;
    public object? Tag => this;

    public bool Applies(DamageIntent intent, IReadOnlyList<object> history)
    {
        if (intent.Amount <= 0) return false;
        object? target = (object?)intent.TargetCreature ?? (object?)intent.TargetPlaneswalker ?? intent.TargetPlayer;
        return Rules.Protection.IsProtectedFrom(target, intent.Source);
    }

    // CR 615.1 — prevention: none of it is dealt.
    public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) => null;
}
