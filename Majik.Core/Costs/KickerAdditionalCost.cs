using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.33 — Kicker. Optional <em>additional</em> cost on top of a
/// spell's mana cost. The caster announces whether they want to pay the
/// kicker (CR 601.2b — modes/optional costs locked in at announcement),
/// and the cast pipeline branches the spell's printed body on the
/// "was kicked?" sentinel at resolution (CR 702.33b — "if [spell] was
/// kicked, …").
///
/// <para>
/// Implemented as an <see cref="IAdditionalCost"/> the caller layers
/// onto a cast via <see cref="Majik.Core.Game.SpellCastFlow"/>'s
/// <c>additionalCosts</c> list (Buyback / sacrifice-rider shape).
/// <see cref="Pay"/> pays the kicker mana and stamps
/// <see cref="Card.WasKicked"/> on the cast card so the resolve body
/// can branch via <c>chosen.AdditionalCostPayments</c> OR the cheaper
/// <c>card.WasKicked</c> read. The flag is cleared at the end of
/// resolution by <see cref="Majik.Core.Game.SpellCastFlow"/>'s
/// cleanup-effect wrapper so a re-cast / blink / token copy doesn't
/// inherit the prior posture (CR 400.7).
/// </para>
///
/// <para>
/// Kicker is <em>not</em> an alternative cost (CR 118.9): the printed
/// mana cost is still paid in full, plus the kicker on top. Pitch /
/// Flashback / Evoke / Overload all replace the printed cost; kicker
/// stacks on it.
/// </para>
/// </summary>
public sealed class KickerAdditionalCost : IAdditionalCost
{
    private readonly ICard _card;
    private readonly ManaCost _kickerCost;

    /// <param name="card">The spell being cast.</param>
    /// <param name="kickerCost">The kicker mana cost.</param>
    /// <param name="paidWithManaCost">CR 601.2f — true when the caster pays
    /// the kicker mana together with the spell's mana cost (the dispatcher
    /// adds <see cref="KickerCost"/> to the total it asks the player to pay;
    /// see <see cref="AddManaPaidWithSpell"/>). <see cref="Pay"/> then only
    /// records that the spell was kicked. False (the default) pays the kicker
    /// from mana already in the pool.</param>
    public KickerAdditionalCost(ICard card, ManaCost kickerCost, bool paidWithManaCost = false)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _kickerCost = kickerCost ?? throw new ArgumentNullException(nameof(kickerCost));
        PaidWithManaCost = paidWithManaCost;
    }

    public ManaCost KickerCost => _kickerCost;

    /// <summary>The kicker mana is part of the spell's total cost (CR 601.2f).</summary>
    public bool PaidWithManaCost { get; }

    /// <summary>
    /// CR 601.2f — the total cost is the mana cost (or alternative cost) plus
    /// additional costs. Adds the kicker mana of every kicker in
    /// <paramref name="additional"/> that is paid with the mana cost.
    /// </summary>
    public static ManaCost AddManaPaidWithSpell(ManaCost cost, IReadOnlyList<IAdditionalCost>? additional)
    {
        if (additional is null) return cost;
        foreach (var kicker in additional.OfType<KickerAdditionalCost>())
        {
            if (kicker.PaidWithManaCost) cost = cost.Combine(kicker.KickerCost);
        }
        return cost;
    }
    /// <summary>
    /// CR 601.2f — the total cost of a cast for its mana cost: the printed
    /// mana cost plus the mana of each kicker in <paramref name="additional"/>
    /// paid with it, then cost increases, less cost reductions (floored at
    /// zero once). With no kicker this is the plain effective cost.
    /// </summary>
    public static ManaCost TotalCost(ICard card, Player caster, IEnumerable<Player>? allPlayers, IReadOnlyList<IAdditionalCost>? additional)
    {
        // CR 709.3 — a split card cast with no half chosen is its left half: its
        // printed cost is that half's, not both halves' combined (CR 709.4b).
        if (card is Card { CastFace: null } concrete && CastFaces.For(card, alternativeCost: null) is { } face)
        {
            using (concrete.ReadAsFace(face))
                return TotalCost(card, caster, allPlayers, additional);
        }
        return CostReduction.GetEffectiveCost(card, caster, allPlayers,
            AddManaPaidWithSpell(ManaCost.Parse(card.ManaCost ?? ""), additional));
    }

    public ICard Card => _card;

    public string Description => $"Kicker {_kickerCost}";

    /// <summary>
    /// CR 702.33 — Kicker is always optional. Legality reduces to
    /// "can the caster produce the kicker mana?". The caller decides
    /// whether to layer the cost; if it's layered, the pipeline must
    /// pay it (no partial / skip semantics inside the additional-cost
    /// loop — skipping means not layering it).
    /// </summary>
    public bool CanPay(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        if (PaidWithManaCost) return true; // paid with the mana cost (CR 601.2f)
        return caster.ManaPool.Pay(_kickerCost).Success;
    }

    /// <summary>
    /// CR 702.33 / CR 601.2f — pay the kicker mana and stamp the
    /// resolving card so the resolve body's "if [spell] was kicked"
    /// branch (CR 702.33b) fires. Returns true on success; on failure
    /// the card is NOT stamped (no half-paid kicker leaks into the
    /// resolution branch).
    /// </summary>
    public bool Pay(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        if (!PaidWithManaCost && !caster.PayMana(_kickerCost)) return false;
        if (_card is Card concrete)
        {
            concrete.SetWasKicked(true);
        }
        return true;
    }
}
