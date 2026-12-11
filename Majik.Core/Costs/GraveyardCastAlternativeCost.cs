using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 118.9 — generic "you may cast this card from your graveyard"
/// alternative cost. Used by Lurrus of the Dream-Den ("During each of
/// your turns, you may cast one permanent spell with mana value 2 or
/// less from your graveyard"). Unlike <see cref="FlashbackAlternativeCost"/>,
/// the card returns to its default destination on resolution — for
/// permanents that means the battlefield, no post-resolution exile.
///
/// <para>
/// Once-per-turn / "permanent spell only" / mana-value gate are NOT
/// enforced here — those belong to the granting effect (e.g.
/// <see cref="Majik.Core.CardData.Factories.LurrusOfTheDreamDenFactory"/>'s
/// <c>LurrusGraveyardCastGate</c>). The alt-cost itself only checks the
/// zone + ownership invariants common to every "cast from graveyard"
/// alt cost, and delegates the rest to an optional
/// <see cref="IGraveyardCastGate"/> consulted at cast time and again at
/// resolution-bookkeeping time.
/// </para>
/// </summary>
public sealed class GraveyardCastAlternativeCost : IAlternativeCost
{
    public string Description { get; }
    public ManaCost AlternativeManaCost { get; }
    private readonly IGraveyardCastGate? _gate;

    /// <summary>
    /// CR 118.8 — optional life rider paid in addition to the mana cost.
    /// 0 for plain graveyard casts (Lurrus / Yawgmoth's Will, where the
    /// alt cost is just "play it from the graveyard for its mana cost").
    /// &gt; 0 for grants that tack on a life payment — Festival of Embers'
    /// "by paying 1 life in addition to their other costs". Paid in
    /// <see cref="OnResolved"/>, mirroring <see cref="PitchAlternativeCost.LifeCost"/>.
    /// </summary>
    public int LifeCost { get; }

    /// <summary>CR 118.8 — the way of casting is the card's own "by … in
    /// addition to paying its other costs": the cast-costs judge adds that
    /// cost, read from the card (<see cref="Card.PrintedGraveyardCastCost"/>).</summary>
    public bool PaysPrintedCost { get; init; }

    public GraveyardCastAlternativeCost(
        string description,
        ManaCost cost,
        IGraveyardCastGate? gate = null,
        int lifeCost = 0)
    {
        if (lifeCost < 0) throw new ArgumentOutOfRangeException(nameof(lifeCost));
        Description = description ?? throw new ArgumentNullException(nameof(description));
        AlternativeManaCost = cost ?? throw new ArgumentNullException(nameof(cost));
        _gate = gate;
        LifeCost = lifeCost;
    }

    /// <summary>Whether <paramref name="other"/> charges what this one does
    /// beyond the mana: the life, and a limited permission to use up
    /// (CR 601.3).</summary>
    internal bool SameRidersAs(GraveyardCastAlternativeCost other) =>
        LifeCost == other.LifeCost && PaysPrintedCost == other.PaysPrintedCost
        && (_gate is null || other._gate is not null);

    public bool CanCastFor(ICard card, Player caster)
    {
        if (card.Zone != ZoneType.Graveyard) return false;
        if (!ReferenceEquals(card.Owner, caster)) return false;
        // CR 118.4 — a player can't announce a cost they can't pay. The mana
        // cost here is the card's printed cost (Festival adds the life rider
        // "in addition to their other costs"), so the life rider gate is the
        // only extra affordability check this alt cost owns.
        if (!Majik.Core.Rules.LifePayment.CanPay(caster, LifeCost)) return false;
        if (_gate != null && !_gate.CanCast(card, caster)) return false;
        return true;
    }

    internal bool AllowsAnnouncement(ICard card, Player caster, int x) => _gate?.CanCast(card, caster, x) != false;

    /// <summary>Confirm the permission is still available before payment (CR 601.2h).</summary>
    public bool CanPayAtCast(ICard card, Player caster) => _gate?.CanCast(card, caster) != false;

    /// <summary>
    /// CR 601.2h — paid as the spell is cast, not when it resolves: pay the life and use the once-per-turn permission.
    /// A spell that is countered or otherwise leaves the stack has still paid it.
    /// </summary>

    public void PayAtCast(ICard card, Player caster)
    {
        // Default destination — the card moves to the battlefield (for
        // permanents) via the normal post-resolution path.
        // CR 118.8 — pay the optional life rider (Festival of Embers' +1 life).
        Majik.Core.Primitives.Fx.PayLife(caster, LifeCost);
        // Notify the optional gate that a cast was performed, so once-per-turn
        // predicates can tick.
        _gate?.NotePerformed(card, caster);
    }

    /// <summary>Nothing to do on resolution: the cost was paid at cast (<see cref="PayAtCast"/>).</summary>
    public void OnResolved(ICard card, Player caster) { }
}

/// <summary>
/// Hook interface consulted by <see cref="GraveyardCastAlternativeCost"/>.
/// Implementers encode the granting effect's specific predicate ("permanent
/// spell with mv 2 or less, once per your turn", etc.) and any post-cast
/// bookkeeping (turn counter increments, etc.).
/// </summary>
public interface IGraveyardCastGate
{
    /// <summary>Return true if the alt cost is currently legal for this
    /// caster + card. False short-circuits <see cref="GraveyardCastAlternativeCost.CanCastFor"/>.</summary>
    bool CanCast(ICard card, Player caster);

    /// <summary>Judge the proposed spell after its X is announced (CR 601.2e).</summary>
    bool CanCast(ICard card, Player caster, int x) => CanCast(card, caster);

    /// <summary>Called from <see cref="GraveyardCastAlternativeCost.OnResolved"/>
    /// after the spell resolves. Used to consume a "once per turn" slot.</summary>
    void NotePerformed(ICard card, Player caster);
}
