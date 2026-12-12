using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Events;

/// <summary>
/// CR 701.16 — event fired the moment a permanent is <b>sacrificed</b>
/// (an additional cost, a sacrifice effect, Annihilator, or an edict), i.e.
/// when that permanent leaves the battlefield <em>as a sacrifice</em> for
/// its owner's graveyard. In a game the zone service announces it with the
/// move, whoever made it (#5315): after the <see cref="CardMovedEvent"/>s of the
/// event the sacrifice was part of and before it closes
/// (<see cref="CardsMovedTogetherEvent"/>), so the abilities of the permanents
/// that left, a Mayhem Devil sacrificed with the rest, look back at it (CR
/// 603.10a, #5344). It is published AFTER the zone move completes (the card is
/// already in the graveyard when subscribers observe the event), so a payoff that pulls
/// the card back (It That Betrays — "put that card onto the battlefield
/// under your control") reads it from the graveyard.
///
/// <para>
/// This is the dedicated sacrifice-detection surface that "Whenever a/an
/// [player/opponent] sacrifices a [permanent]" triggers subscribe to.
/// Unlike a raw <see cref="CardMovedEvent"/> Battlefield → Graveyard
/// condition — which can't distinguish a sacrifice from a destroy / SBA
/// death — this event fires ONLY on a
/// real sacrifice and carries enough context to filter correctly:
/// <list type="bullet">
///   <item><see cref="SacrificingPlayer"/> — the player who sacrificed the
///     permanent (CR 701.16a — "its controller"), so a trigger can scope
///     to "an opponent sacrifices …" (It That Betrays) vs "you sacrifice …"
///     (Writhing Chrysalis).</item>
///   <item><see cref="WasToken"/> — whether the sacrificed permanent was a
///     token, so "sacrifices a <b>nontoken</b> permanent" (It That Betrays)
///     can skip tokens (a token in the graveyard ceases to exist as an SBA
///     per CR 111.7 — there is nothing to steal).</item>
/// </list>
/// </para>
/// </summary>
public class PermanentSacrificedEvent : GameEvent
{
    public Primitives.SacrificeCause Cause { get; init; }

    /// <summary>The permanent that was sacrificed. By the time the event is
    /// published it is already in its owner's graveyard (CR 701.16a — the
    /// permanent is put into its owner's graveyard); inspect
    /// <see cref="ICard.Zone"/> for its current zone.</summary>
    public ICard SacrificedCard { get; }

    /// <summary>The player who sacrificed the permanent (CR 701.16a — the
    /// permanent's controller at the time of the sacrifice). The
    /// triggering player a "whenever an opponent sacrifices …" /
    /// "whenever you sacrifice …" clause scopes against (CR 109.5).</summary>
    public Player SacrificingPlayer { get; }

    /// <summary>Whether the sacrificed permanent was a token (CR 111.7). A
    /// "nontoken permanent" clause (It That Betrays) skips the event when
    /// this is <see langword="true"/>.</summary>
    public bool WasToken { get; }

    /// <summary>The move that was the sacrifice, which the zone service set when it
    /// announced it (null for an event made by hand): where a sacrifice
    /// trigger looks back at the game as it was before the move (CR 603.10a).</summary>
    internal CardMovedEvent? Move { get; set; }

    /// <summary>The event of simultaneous moves the sacrifice was part of (#5344).</summary>
    internal SimultaneousMoves? Simultaneous => Move?.Simultaneous;

    public PermanentSacrificedEvent(ICard sacrificedCard, Player sacrificingPlayer, bool wasToken)
        : base()
    {
        SacrificedCard = sacrificedCard ?? throw new ArgumentNullException(nameof(sacrificedCard));
        SacrificingPlayer = sacrificingPlayer ?? throw new ArgumentNullException(nameof(sacrificingPlayer));
        WasToken = wasToken;
    }
}
