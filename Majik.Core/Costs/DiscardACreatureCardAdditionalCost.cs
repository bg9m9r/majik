using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, discard a creature card." —
/// non-mana additional cost (CR 601.2f / CR 701.16) restricted to creature
/// cards in the caster's hand. Used by Faithless Salvaging's printed
/// flashback rider ("Flashback—Discard a creature card.") and any other
/// "discard a creature card" alt/additional cost shape.
///
/// Sibling of <see cref="SacrificeACreatureAdditionalCost"/> — same v1
/// deterministic-picker pattern (first eligible creature card in hand)
/// because the engine has no agent-side "choose a card to discard" prompt
/// yet (same queue as Liliana of the Veil / Faithless Looting). After
/// payment, <see cref="Discarded"/> exposes the chosen card for downstream
/// effects that reference "the discarded creature".
/// </summary>
public sealed class DiscardACreatureCardAdditionalCost : IAdditionalCost, IChooseCardToDiscardCost
{
    /// <summary>The creature card the player chose (CR 601.2h).</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public string Description => "discard a creature card";

    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null
            ? Array.Empty<ICard>()
            : player.Zones.Hand.GetCards().Where(c => CurrentTypes.HasType(c, CardType.Creature)).ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell)
    {
        if (caster == null) return false;
        return AdditionalCostHand.Without(caster, spell)
            .Any(c => CurrentTypes.HasType(c, CardType.Creature));
    }

    public bool Pay(Player caster)
    {
        var pick = ChosenDiscard.DiscardChosen(this, caster);
        if (pick == null) return false;
        Discarded = pick;
        return true;
    }

    void ICost.Pay(Player player)
    {
        if (!Pay(player))
            throw new Majik.Core.Domain.Exceptions.InvalidPlayerActionException($"Cannot pay {Description}.");
    }
}
