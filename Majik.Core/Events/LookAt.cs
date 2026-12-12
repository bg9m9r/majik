using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Events;

/// <summary>
/// The one place an effect that says "look at" tells the player what they saw
/// (#4391). A look is not a reveal: CR 701.20 makes a reveal public, while a
/// player who looks at a card (CR 401.7: a card in a hidden zone is seen by
/// the player an effect names, not by everyone) learns it privately. Each
/// card looked at is published as a <see cref="CardRevealedEvent"/> whose
/// <see cref="CardRevealedEvent.Viewers"/> is the looking player alone, so a
/// client shows it to that player and masks it for everyone else.
/// An effect that reads the cards of a hidden zone for a player to see and
/// publishes nothing is the defect this closes: route it through here.
/// </summary>
public static class LookAt
{
    /// <summary>"Look at the top <paramref name="count"/> card(s) of
    /// <paramref name="libraryOwner"/>'s library." Returns the cards seen, top
    /// first; an empty library publishes nothing.</summary>
    public static IReadOnlyList<ICard> TopOfLibrary(
        IEventBus? bus, Player looker, Player libraryOwner, string reason, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(looker);
        ArgumentNullException.ThrowIfNull(libraryOwner);
        var seen = libraryOwner.Zones.Library.GetCards().Take(count).ToList();
        Publish(bus, looker, libraryOwner, ZoneType.Library, seen, reason);
        return seen;
    }

    /// <summary>"Look at target player's hand." Returns the hand; an empty hand
    /// publishes nothing.</summary>
    public static IReadOnlyList<ICard> Hand(
        IEventBus? bus, Player looker, Player handOwner, string reason)
    {
        ArgumentNullException.ThrowIfNull(looker);
        ArgumentNullException.ThrowIfNull(handOwner);
        var seen = handOwner.Zones.Hand.GetCards().ToList();
        Publish(bus, looker, handOwner, ZoneType.Hand, seen, reason);
        return seen;
    }

    /// <summary>Publish a look at already-read <paramref name="cards"/> (owned by
    /// <paramref name="owner"/>, in <paramref name="from"/>) to the looker only.</summary>
    public static void Publish(
        IEventBus? bus, Player looker, Player owner, ZoneType from, IEnumerable<ICard> cards, string reason)
    {
        var viewers = new[] { looker };
        foreach (var card in cards)
        {
            if (from is ZoneType.Library or ZoneType.Hand) HiddenZoneReveals.DuringInstruction(card, from, owner, viewers);
            bus?.Publish(new CardRevealedEvent(card, owner, from, reason, viewers));
        }
    }
}
