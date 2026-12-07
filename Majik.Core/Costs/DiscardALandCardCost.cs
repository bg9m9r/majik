using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// "Discard a land card." — activated-ability cost (CR 117.1 /
/// CR 701.16a) that requires the controller to discard one <b>land</b>
/// card from their hand.
///
/// The land-card-restricted sibling of <see cref="DiscardACardCost"/> /
/// <see cref="DiscardACreatureCardCost"/>: same <see cref="ICost"/> shape
/// (so it slots directly into an
/// <see cref="Majik.Core.Abilities.ActivatedAbility"/> cost list), but the
/// affordability gate + chooser are filtered to cards whose type set
/// includes <see cref="CardType.Land"/>. Canonical case: Borborygmos
/// Enraged's "Discard a land card: Borborygmos Enraged deals 3 damage to
/// any target."
///
/// "Land card" matches any card whose type set includes
/// <see cref="CardType.Land"/> (so basics, nonbasics, and land-typed duals
/// all qualify — CR 305.1), exactly as
/// <see cref="DiscardACreatureCardCost"/> matches creature cards for the
/// activated-ability cost shape.
///
/// ## The player's choice
///
/// The activation dispatch (<c>SacrificeCostPrompt.ChooseSacrificesAsync</c>)
/// asks the controller which eligible card to discard before the costs are
/// paid (a cancellable pick of one, CR 602.2b, 601.2h) and sets
/// <see cref="Target"/>. <see cref="Pay"/> never picks for the player
/// (<see cref="ChosenDiscard.Resolve"/>): with no valid choice it pays only
/// when exactly one card is eligible.
/// </summary>
public sealed class DiscardALandCardCost : IChooseCardToDiscardCost
{
    /// <summary>
    /// The card the controller chose to discard, set by the activation
    /// dispatch (<see cref="IChooseCardToDiscardCost"/>).
    /// </summary>
    public ICard? Target { get; set; }

    /// <inheritdoc/>
    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player?.Zones.Hand.GetCards().Where(c => CurrentTypes.HasType(c, CardType.Land)).ToList() ?? new List<ICard>();

    /// <inheritdoc/>
    public string Description => "discard a land card";

    /// <inheritdoc/>
    /// <remarks>
    /// CR 117.1 — a cost can be paid only if the player has the resources.
    /// "Discard a land card" requires at least one land card in hand;
    /// payable only when the controller's hand holds a card with the
    /// <see cref="CardType.Land"/> type (and, when a <see cref="Target"/>
    /// is nominated, that card is actually a land card in the player's
    /// hand).
    /// </remarks>
    public bool CanPay(Player player)
    {
        // A chosen card no longer in hand is stale and ignored (CR 400.7);
        // the cost is payable while any eligible card is in hand.
        return player != null && EligibleDiscards(player).Count > 0;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// CR 701.16a — discard moves the chosen land card from the player's
    /// hand to their graveyard. Throws when no land card is available to
    /// discard (consistent with <see cref="DiscardACreatureCardCost"/> /
    /// <see cref="ManaCostCost"/>).
    /// </remarks>
    public void Pay(Player player)
    {
        if (player == null) throw new ArgumentNullException(nameof(player));

        // CR 602.2b — the player's choice among the eligible cards (stamped
        // by SacrificeCostPrompt); never the first one in hand.
        var pick = ChosenDiscard.Resolve(this, player);

        // CR 701.8 — route through the central discard chokepoint so a
        // DiscardedEvent fires (wasCost: true) and "Whenever you discard a
        // card …" triggers see it.
        Majik.Core.Primitives.Fx.DiscardCard(player, pick, wasCost: true);
    }
}
