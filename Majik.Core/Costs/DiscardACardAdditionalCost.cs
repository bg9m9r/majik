using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, discard a card." — the plain,
/// single-card discard additional cost (CR 601.2f). Printed verbatim on
/// Wild Guess ({R}{R}, Sorcery) and Tormenting Voice's instant-coloured
/// kin.
///
/// This is the non-disjunctive sibling of
/// <see cref="DiscardACardOrPayLifeAdditionalCost"/> (Bitter Triumph) and
/// <see cref="SacrificeCreatureOrDiscardCardAdditionalCost"/> (Bone Shards):
/// there is only one payment mode, so no choice is involved. It is the
/// spell-cast (<see cref="IAdditionalCost"/>) analogue of
/// <see cref="DiscardACardCost"/> (the activated-ability <see cref="ICost"/>
/// version) — same "discard one card from hand" mechanic, different cost
/// surface. No new engine mechanic; this composes the existing
/// <see cref="IAdditionalCost"/> contract.
///
/// ## v1 picker policy
/// <see cref="Target"/> may be pre-set by the agent to nominate which card
/// to discard. When null, <see cref="Pay"/> deterministically discards the
/// first card in the caster's hand — the same v1 picker policy used by
/// <see cref="DiscardACardCost"/> and the disjunctive discard costs. Full
/// agent-driven discard prompting is deferred behind the same queue as
/// Liliana of the Veil + Faithless Looting.
///
/// ## Empty hand → uncastable (CR 601.2g)
/// "Discard a card" is mandatory, not "may". With an empty hand the cost
/// cannot be paid, so <see cref="CanPay"/> is false and the cast flow's
/// pre-check rejects the spell (CR 601.2g — an additional cost that can't
/// be paid makes the cast illegal).
/// </summary>
public sealed class DiscardACardAdditionalCost : CostWithSource, IAdditionalCost, IChooseCardToDiscardCost
{
    /// <summary>The card the player chose (CR 601.2h), stamped by the cast's
    /// card choice (<see cref="Majik.Core.Game.AdditionalCostChooserPrompt"/>).</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public string Description => "discard a card";

    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null ? Array.Empty<ICard>() : player.Zones.Hand.GetCards().ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell)
    {
        if (caster == null) return false;
        return AdditionalCostHand.Without(caster, spell).Any();
    }

    public bool Pay(Player caster)
    {
        // CR 601.2h, 400.7 — the chosen card while it is still in hand; the
        // cost never picks for the player (ChosenDiscard.Resolve).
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
