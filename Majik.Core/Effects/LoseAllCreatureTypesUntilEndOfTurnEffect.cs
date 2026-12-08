using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1d / 205.3 / 514 — Layer 4 (type-changing) continuous effect that
/// removes every <i>creature</i> subtype from a fixed target creature until
/// the cleanup step (CR 514.2). The subtype-slot sibling of
/// <see cref="LoseKeywordUntilEndOfTurnEffect"/> (Layer 6) and
/// <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/> (Layer 7c): where those strip a
/// keyword / shift P/T on a specific creature with end-of-turn expiry, this
/// one strips the creature-type subtypes.
///
/// Used by Nameless Inversion's "...and loses all creature types until end of
/// turn" rider — paired with a <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(+3, -3)
/// on the same target.
///
/// <para>
/// Only subtypes that are <i>creature</i> types are removed; land / artifact /
/// enchantment / planeswalker subtypes a creature might carry (e.g. an Equipment
/// or Vehicle that is also a creature) are preserved — same conservative
/// carve-out shape used by Stoneforge Masterwork's <c>IsCreatureSubtype</c>
/// predicate. CR 205.3m enumerates creature subtypes as a distinct category.
/// </para>
///
/// The strip runs at Layer 4, <i>after</i> the printed subtype seed (which, for
/// a Changeling creature, is the full creature-type set), so it correctly wipes
/// even a creature that "is every creature type". Any later-timestamp Layer 4
/// ADD-subtype effect re-adds per CR 613.7 timestamp ordering.
/// </summary>
public sealed class LoseAllCreatureTypesUntilEndOfTurnEffect : ContinuousEffect
{
    private readonly Permanent _target;

    public LoseAllCreatureTypesUntilEndOfTurnEffect(Permanent target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
    }

    public override Layer Layer => Layer.Type;

    public override bool ExpiresAtEndOfTurn => true;

    public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    // #4352 — the target may be a land animated into a creature (CR 613.1d).
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars) =>
        chars.Subtypes.RemoveWhere(IsCreatureSubtype);

    /// <summary>CR 205.3m — creature types only; the category comes from
    /// <see cref="CreatureTypes"/>, the one classification.</summary>
    private static bool IsCreatureSubtype(CardSubtype st) => CreatureTypes.IsCreatureType(st);
}
