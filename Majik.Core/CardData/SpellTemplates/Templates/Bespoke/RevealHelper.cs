using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// CR 701.20 — "target player reveals their hand". The hand is shown to every
/// player for as long as the returned scope is alive: dispose it when the
/// revealing effect finishes (<c>using var revealed = RevealHelper.RevealHand(...)</c>).
/// One <see cref="CardRevealedEvent"/> is published per card.
/// </summary>
internal static class RevealHelper
{
    public static IDisposable RevealHand(IEventBus? eventBus, Player player, string reason)
    {
        var hand = player.Zones.Hand.GetCards().ToList();
        var scope = HandReveals.RevealToAll(hand);
        if (eventBus is not null)
        {
            foreach (var card in hand)
            {
                eventBus.Publish(new CardRevealedEvent(card, player, ZoneType.Hand, reason));
            }
        }
        return scope;
    }

    /// <summary>"Look at target player's hand", for an effect that then has the
    /// looker choose: the hand stays shown to <paramref name="viewer"/> only, for
    /// as long as the returned scope is alive. The look itself is published by
    /// <see cref="LookAt.Hand"/>, the one path for a look (#4391, #4394).</summary>
    public static IDisposable LookAtHand(IEventBus? eventBus, Player viewer, Player player, string reason)
    {
        // Shown before it is announced, so a client reading state on the event sees the cards.
        var scope = HandReveals.ShowTo(viewer, player.Zones.Hand.GetCards().ToList());
        LookAt.Hand(eventBus, viewer, player, reason);
        return scope;
    }
}
