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
/// The kicker mana is part of the spell's total cost (CR 601.2f,
/// <see cref="ManaAddedToTotal"/>) and is paid with it; <see cref="Pay"/>
/// only stamps <see cref="Card.WasKicked"/> on the cast card so the resolve body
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
public sealed class KickerAdditionalCost : IAddsManaToTotalCost
{
    private readonly ICard _card;
    private readonly ManaCost _kickerCost;

    /// <param name="card">The spell being cast.</param>
    /// <param name="kickerCost">The kicker mana cost.</param>
    public KickerAdditionalCost(ICard card, ManaCost kickerCost)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _kickerCost = kickerCost ?? throw new ArgumentNullException(nameof(kickerCost));
    }

    public ManaCost KickerCost => _kickerCost;

    /// <summary>CR 601.2f / 702.33a — the kicker mana joins the total.</summary>
    public ManaCost? ManaAddedToTotal(Player caster, ICard? spell) => _kickerCost;

    /// <summary>
    /// CR 601.2f — the total cost of a cast for its mana cost: the printed
    /// mana cost plus the mana of each kicker in <paramref name="additional"/>,
    /// then cost increases, less cost reductions (floored at
    /// zero once). With no kicker this is the plain effective cost.
    /// </summary>
    public static ManaCost TotalCost(ICard card, Player caster, IEnumerable<Player>? allPlayers, IReadOnlyList<IAdditionalCost>? additional) =>
        CostReduction.TotalCost(card, caster, allPlayers, alternative: null, additional);

    public ICard Card => _card;

    public string Description => $"Kicker {_kickerCost}";

    /// <summary>
    /// CR 702.33 — Kicker is optional: the caller decides whether to layer
    /// it. Its mana is in the total cost, so whether it can be paid is the
    /// payment's question (<see cref="Majik.Core.Payments.Payment"/>).
    /// </summary>
    public bool CanPay(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        return true;
    }

    /// <summary>
    /// CR 702.33b — stamp the resolving card so the resolve body's "if
    /// [spell] was kicked" branch fires. Called by the payment, after it has
    /// validated that the total (the kicker mana in it) can be paid.
    /// </summary>
    public bool Pay(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        if (_card is Card concrete)
        {
            concrete.SetWasKicked(true);
        }
        return true;
    }
}
