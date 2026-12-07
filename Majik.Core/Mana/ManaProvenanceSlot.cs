using Majik.Core.Cards;
using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

/// <summary>
/// One unit of colored floating mana, tagged with the source that produced
/// it — the producing <see cref="Majik.Core.Abilities.IManaAbility"/> (Arena
/// of Glory's exert) or any stable per-source token (Roku's firebending
/// trigger) (CR 106.4 — a mana's provenance is a property of the mana,
/// tracked per-slot, not a player-scoped counter). The ledger of these slots
/// lives on
/// <see cref="Majik.Core.Players.Player"/> and mirrors the colored buckets of
/// the (bucketed, count-only) <see cref="Majik.Core.ValueObjects.ManaPool"/>:
/// one slot per colored unit a provenance-stamped source added.
///
/// <para>Slot-level provenance is what lets a card react to "if THAT mana
/// (the mana this specific source produced) is spent on THIS spell"
/// (Arena of Glory's exert: haste only to the creature the {R}{R} paid for;
/// CR 702.10). The <see cref="OnSpent"/> callback fires from
/// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> when the resolver
/// consumes this slot to pay a cost, carrying the object the mana was spent
/// on (the cast card, or <c>null</c> for a non-spell context such as an
/// ability activation).</para>
///
/// <para>Generic mana is never tagged (no color to match at spend time), so
/// the ledger only ever holds WUBRG slots.</para>
/// </summary>
public sealed class ManaProvenanceSlot
{
    /// <summary>
    /// The source that produced this unit of mana — a
    /// <see cref="Majik.Core.Abilities.IManaAbility"/> for activated mana
    /// (Arena of Glory's exert) or any stable token for trigger-added mana
    /// (Roku's firebending). Matched by reference when consuming/removing
    /// slots.
    /// </summary>
    public object Source { get; }

    /// <summary>Color of the produced mana unit (always a WUBRG color).</summary>
    public ManaColor Color { get; }

    /// <summary>
    /// Optional spend-restriction rider on this unit of mana (CR 106.4 —
    /// "Some abilities produce mana with a restriction on how that mana can
    /// be spent."). When non-null, the
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> may only let this
    /// slot pay a cost whose context (the spell being cast) satisfies the
    /// restriction's predicate; otherwise the slot's mana is treated as
    /// unavailable for that payment and stays floating. <c>null</c> ⇒
    /// vanilla mana, spendable on any cost. Ancient Ziggurat ("creature
    /// spell only"), Cavern of Souls (chosen-type creature), Eldrazi Temple
    /// ("Eldrazi spells/abilities") all stamp this.
    /// </summary>
    public SpendRestriction? Restriction { get; }

    /// <summary>
    /// Optional reaction fired when this slot is spent paying a cost. The
    /// argument is the object the mana was spent on — the cast
    /// <see cref="ICard"/> for a spell, or <c>null</c> for a non-spell
    /// context (ability activation, no card supplied). The card stamping the
    /// slot owns this delegate, so card-specific behavior (grant haste to a
    /// creature spell) stays in the factory, not the resolver.
    /// </summary>
    public Action<ICard?>? OnSpent { get; }

    /// <summary>
    /// CR 500.4 exception — when <c>true</c>, this unit of mana does NOT empty
    /// from the pool as steps and phases end ("Until end of turn, you don't
    /// lose this mana as steps and phases end" — Karn, Legacy Reforged; CR
    /// 106.4 / 500.4). The
    /// <see cref="Majik.Core.Players.Player.EmptyManaPool(bool)"/> sweep keeps
    /// a doesn't-empty slot (and its colored/colorless pool unit) floating on a
    /// step/phase-boundary empty, and only clears it on the end-of-turn empty
    /// (CR 514.2 — the "until end of turn" rider then lapses). <c>false</c> ⇒
    /// vanilla mana that empties at every step/phase boundary.
    /// </summary>
    public bool DoesNotEmpty { get; }

    public ManaProvenanceSlot(
        object source,
        ManaColor color,
        Action<ICard?>? onSpent = null,
        SpendRestriction? restriction = null,
        bool doesNotEmpty = false)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Color = color;
        OnSpent = onSpent;
        Restriction = restriction;
        DoesNotEmpty = doesNotEmpty;
    }

    /// <summary>#4455 — whether this unit's effect does something for
    /// <paramref name="spell"/>, the spell being cast (null: not a spell).</summary>
    internal bool AppliesTo(ICard? spell) => OnSpent is not null && EffectAppliesTo(Source, spell);

    /// <summary>The one reading of "this mana's effect applies to this spell"
    /// (<see cref="Abilities.ManaAbility.ProvenanceAppliesTo"/>), for mana in
    /// the pool and for a source not yet tapped.</summary>
    internal static bool EffectAppliesTo(object source, ICard? spell) =>
        spell is not null && ((source as Abilities.ManaAbility)?.ProvenanceAppliesTo?.Invoke(spell) ?? true);

    /// <summary>
    /// Whether this slot's mana may be spent on <paramref name="spentOn"/>
    /// (the spell being cast, or <c>null</c> for a non-spell context such as
    /// an ability-activation cost). Unrestricted slots return <c>true</c>
    /// unconditionally; restricted slots delegate to the
    /// <see cref="SpendRestriction"/> predicate, which treats a null spell as
    /// "no permission" (CR 106.4 — the restriction only allows the named kind
    /// of spend).
    /// </summary>
    public bool CanSpendOn(Majik.Core.Spells.ISpell? spentOn)
    {
        if (Restriction is null) return true;
        return Restriction.SatisfiedBy(spentOn);
    }

    /// <summary>
    /// CR 106.4 — whether this slot's mana may be spent under
    /// <paramref name="context"/> (a spell-cast, ability-cost, or "none" spend).
    /// Unrestricted slots return <c>true</c> unconditionally; restricted slots
    /// defer to <see cref="ManaSpendContext.Permits(SpendRestriction?)"/>, which
    /// evaluates the right half of the restriction (spell predicate for a spell
    /// spend, ability predicate for an ability-cost spend) and denies a
    /// <see cref="ManaSpendContext.None"/> spend.
    /// </summary>
    public bool CanSpendOn(ManaSpendContext context) => context.Permits(Restriction);
}
