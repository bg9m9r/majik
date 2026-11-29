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

    /// <summary>"Look at target player's hand": the hand is shown to
    /// <paramref name="viewer"/> only, for as long as the returned scope is
    /// alive. The events name the viewer so no one else is told the cards.</summary>
    public static IDisposable LookAtHand(IEventBus? eventBus, Player viewer, Player player, string reason)
    {
        var hand = player.Zones.Hand.GetCards().ToList();
        var scope = HandReveals.ShowTo(viewer, hand);
        if (eventBus is not null)
        {
            foreach (var card in hand)
            {
                eventBus.Publish(new CardRevealedEvent(card, player, ZoneType.Hand, reason, new[] { viewer }));
            }
        }
        return scope;
    }
}