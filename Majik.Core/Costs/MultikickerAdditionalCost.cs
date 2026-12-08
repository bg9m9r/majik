using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.32 — Multikicker. A kicker ability (CR 702.33) that "may be paid
/// any number of times" as the spell is cast. The caster chooses how many
/// times to pay the kicker cost at announcement (CR 601.2b — the number of
/// times is locked in then), and the spell's resolution scales on the count
/// (CR 702.32c — "if a spell was kicked N times, …"). Everflowing Chalice
/// ("enters with a charge counter on it for each time it was kicked") is the
/// canonical scaling payoff.
///
/// <para>
/// Implemented as an <see cref="IAdditionalCost"/> the caller layers onto a
/// cast via <see cref="Majik.Core.Game.SpellCastFlow"/>'s
/// <c>additionalCosts</c> list — the same shape as
/// <see cref="KickerAdditionalCost"/>, but parameterized by a
/// <see cref="Times"/> multiplicity instead of a single yes/no kick. The
/// caller (bot decision layer, UI, scripted test) decides how many times to
/// pay — bounded by available mana — and constructs this with that count.
/// </para>
///
/// <para>
/// <see cref="Pay"/> drains the per-kick mana cost <see cref="Times"/> times
/// and stamps <see cref="Card.SetTimesKicked"/> on the cast card so the
/// resolve body / ETB rider can read the count via
/// <c>card.TimesKicked</c> (and the binary <c>card.WasKicked</c> for
/// "was it kicked at all?"). The count is cleared at end of resolution by
/// <see cref="Majik.Core.Game.SpellCastFlow"/>'s Kicker cleanup wrapper so a
/// re-cast / blink / token copy doesn't inherit the prior posture (CR 400.7).
/// </para>
///
/// <para>
/// Like Kicker, Multikicker is an <em>additional</em> cost (CR 601.2f), not
/// an alternative cost (CR 118.9): the printed mana cost is still paid in
/// full, plus the kicker cost once per kick on top. A <see cref="Times"/> of
/// 0 means "declined to multikick" — legal, no mana spent, the spell resolves
/// with <c>TimesKicked == 0</c>.
/// </para>
/// </summary>
public sealed class MultikickerAdditionalCost : IAddsManaToTotalCost
{
    private readonly ICard _card;
    private readonly ManaCost _perKickCost;

    /// <param name="card">The spell being cast.</param>
    /// <param name="perKickCost">The mana cost of a single kick (Everflowing
    /// Chalice — {2}).</param>
    /// <param name="times">How many times the caster chose to pay the kicker
    /// (0..N, bounded by available mana by the caller). 0 is legal — the spell
    /// is cast without any kick.</param>
    public MultikickerAdditionalCost(ICard card, ManaCost perKickCost, int times)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _perKickCost = perKickCost ?? throw new ArgumentNullException(nameof(perKickCost));
        if (times < 0) throw new ArgumentOutOfRangeException(nameof(times));
        Times = times;
    }

    /// <summary>How many times the caster chose to pay the kicker (CR 702.32a).</summary>
    public int Times { get; }

    public ManaCost PerKickCost => _perKickCost;
    public ICard Card => _card;

    public string Description =>
        Times <= 0 ? "Multikicker (not paid)" : $"Multikicker {_perKickCost} ×{Times}";

    /// <summary>CR 601.2f / 702.33c — the multikicker mana, <see cref="Times"/>
    /// times over, joins the total; null when not kicked.</summary>
    public ManaCost? ManaAddedToTotal(Player caster, ICard? spell)
    {
        if (Times <= 0) return null;
        var total = _perKickCost;
        for (var i = 1; i < Times; i++) total = total.Combine(_perKickCost);
        return total;
    }

    /// <summary>Whether the mana can be paid is the payment's question
    /// (<see cref="Majik.Core.Payments.Payment"/>): the cost has no other
    /// part.</summary>
    public bool CanPay(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        return true;
    }

    /// <summary>
    /// CR 702.33c — stamp the resolving card's kick count so the resolve
    /// body / ETB rider (Everflowing Chalice's "for each time it was kicked")
    /// can scale on it. Called by the payment, after it has validated the
    /// total.
    /// </summary>
    public bool Pay(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        if (_card is Card concrete)
        {
            concrete.SetTimesKicked(Math.Max(0, Times));
        }
        return true;
    }
}
