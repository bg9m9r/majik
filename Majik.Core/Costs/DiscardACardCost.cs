using Majik.Core.Cards;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Discard a card." — activated-ability cost (CR 117.1 / CR 701.16a) that
/// requires the controller to discard one card from their hand. Distinct
/// from <see cref="DiscardSelfCost"/>, which discards the activated
/// ability's own card.
///
/// Implements <see cref="ICost"/> so it slots directly into an
/// <see cref="Majik.Core.Abilities.ActivatedAbility"/> cost list alongside
/// mana costs (e.g. Psychic Frog's "Discard a card: Put a +1/+1 counter on
/// Psychic Frog.", or any "{X}, discard a card:" composite cost).
///
/// ## The choice of card
///
/// The activation dispatch (<c>SacrificeCostPrompt.ChooseSacrificesAsync</c>)
/// asks the controller which card to discard before the costs are paid and
/// sets <see cref="Target"/> (CR 602.2b, 601.2h). <see cref="Pay"/> falls back to the
/// first card in hand only when nothing was chosen (a path with no agent).
/// </summary>
public sealed class DiscardACardCost : ICost
{
    /// <summary>
    /// The card the controller chose to discard, set by the activation
    /// dispatch. When null, or no longer in hand, the cost discards the first
    /// card in the controller's hand.
    /// </summary>
    public ICard? Target { get; set; }

    /// <inheritdoc/>
    public string Description => "discard a card";

    /// <inheritdoc/>
    /// <remarks>
    /// CR 117.1 — a cost can be paid only if the player has the resources.
    /// "Discard a card" requires at least one card in hand; payable only
    /// when <see cref="Player.Zones.Hand"/> is non-empty (and, when a
    /// <see cref="Target"/> is nominated, that card is actually in the
    /// player's hand).
    /// </remarks>
    public bool CanPay(Player player)
    {
        if (player == null) return false;
        // A nominee no longer in hand is stale and ignored (CR 400.7).
        return player.Zones.Hand.GetCards().Any();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// CR 701.16a — discard moves the chosen card from the player's hand
    /// to their graveyard. Throws when no card is available to discard
    /// (consistent with <see cref="ManaCostCost"/> / <see cref="DiscardSelfCost"/>).
    /// </remarks>
    public void Pay(Player player)
    {
        if (player == null) throw new ArgumentNullException(nameof(player));

        // CR 400.7 — a nominee counts only while it is in this player's
        // hand; a stale one (discarded or moved since) is ignored.
        var pick = Target is { } nominee && player.Zones.Hand.ContainsCard(nominee)
            ? nominee
            : player.Zones.Hand.GetCards().FirstOrDefault();
        if (pick == null)
            throw new InvalidPlayerActionException(
                $"Cannot pay {Description}: {player.Name}'s hand is empty.");

        // CR 701.8 — route through the central discard chokepoint so a
        // DiscardedEvent fires (wasCost: true) and "Whenever you discard a
        // card …" triggers see it.
        Majik.Core.Primitives.Fx.DiscardCard(player, pick, wasCost: true);
    }
}
