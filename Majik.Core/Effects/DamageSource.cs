using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// #3991 — CR 120.1 / 609.7: the source of damage dealt while a spell or
/// ability resolves. <see cref="Services.StackResolver"/> enters a scope for
/// the object it resolves and restores the previous one in a <c>finally</c>,
/// so a resolution nested inside an effect (a trigger resolved by an effect,
/// a copy) sees its own source and the outer one comes back afterwards. The
/// value is <see cref="AsyncLocal{T}"/>: it follows the resolution across
/// awaits, and a simulation clone resolving on its own flow sees only its own.
/// </summary>
public static class DamageSourceScope
{
    private static readonly AsyncLocal<object?> Resolving = new();

    /// <summary>The stack object resolving on this flow, or null.</summary>
    public static object? Current => Resolving.Value;

    /// <summary>Make <paramref name="stackObject"/> the resolving object until
    /// the returned handle is disposed; disposing restores the previous one.</summary>
    public static IDisposable Enter(object? stackObject)
    {
        var previous = Resolving.Value;
        Resolving.Value = stackObject;
        return new Restore(previous);
    }

    /// <summary>
    /// CR 120.1 / 609.7 — the source object of a stack object's damage: a
    /// spell's card, or an ability's source. The card object keeps its
    /// characteristics after it leaves its zone, so a source that has left
    /// (a creature sacrificed to pay for its own ability) is read as it last
    /// existed, apart from effects that ended when it left (CR 400.7).
    /// </summary>
    public static object? SourceOf(object? stackObject) => stackObject switch
    {
        null => null,
        Spells.ISpell spell => spell.Card,
        Abilities.IActivatedAbility activated => activated.Source,
        Abilities.ITriggeredAbility triggered => triggered.Source,
        _ => stackObject,
    };

    private sealed class Restore(object? previous) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            Resolving.Value = previous;
        }
    }
}

/// <summary>
/// #3991 — what the rules read from a damage source, in one place: lifelink
/// (CR 702.15b), deathtouch (702.2b), infect (702.90b-c) and wither
/// (702.80a) apply to any damage the source deals, combat or not, and toxic
/// (702.164c) to its combat damage. All are read from the source as it is (or
/// last existed) when the damage is dealt.
/// </summary>
public sealed record DamageSourceInfo(
    object Source,
    Player? Controller,
    bool Lifelink,
    bool Deathtouch,
    bool MinusCountersToCreatures,
    bool PoisonToPlayers,
    int Toxic)
{
    public static DamageSourceInfo Of(object source)
    {
        var card = source as ICard;
        var perm = source as Permanent;
        return new DamageSourceInfo(
            source,
            card?.Controller ?? card?.Owner ?? source as Player,
            perm is not null && CombatAbilities.HasLifelink(perm),
            perm is not null && CombatAbilities.HasDeathtouch(perm),
            CombatAbilities.DealsCreatureDamageAsMinusCounters(perm),
            CombatAbilities.DealsPlayerDamageAsPoison(perm),
            CombatAbilities.GetToxic(perm));
    }
}
