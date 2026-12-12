using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, discard a card or pay {5}."
/// — Lightning Axe ({R}, Instant). Disjunctive additional cost
/// (CR 601.2f) where the caster picks ONE of the two payment modes at
/// announcement time: discard a card, or pay the generic mana
/// <see cref="ManaCost"/> (printed {5}) on top of the spell's mana cost.
///
/// ## v1 picker policy
/// Sibling shape to <see cref="DiscardACardOrPayLifeAdditionalCost"/>
/// (Bitter Triumph). v1 deterministic preference: <b>discard a card
/// first</b> when one is available — matches the printed wording's
/// first-mode preference and the canonical Lightning Axe play
/// (discarding a dead card / madness enabler is almost always cheaper
/// than spending five mana). When the caster's hand is empty but the
/// mana is producible, the pay-mana mode is used. <see cref="CanPay"/>
/// is the OR of the two modes — payable so long as EITHER mode is.
///
/// After payment exactly one of <see cref="Discarded"/> or
/// <see cref="PaidMana"/> is set, never both.
///
/// ## Deferred (v1 gaps)
/// - <b>Agent-driven mode choice</b>: v1 picks discard-first when both
///   are payable. Full agent prompt ("would you rather discard a card or
///   pay {5}?") shares a queue with <see cref="DiscardACardCost"/>'s
///   deferred discard-target prompt.
/// </summary>
public sealed class DiscardACardOrPayManaAdditionalCost : CostWithSource, IAddsManaToTotalCost, IChooseCardToDiscardCost, IChooseCostOption
{
    public static readonly ManaCost ManaAmount = ManaCost.Parse("{5}");

    /// <summary>The card the player chose to discard (CR 601.2h).</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public bool PaidMana { get; private set; }

    public string Description => $"discard a card or pay {ManaAmount}";

    /// <summary>The cards the discard may use: the hand. (Which half is paid
    /// is not yet the player's choice: #4015.)</summary>
    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null || ChosenOption == 1 ? Array.Empty<ICard>() : player.Zones.Hand.GetCards().ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell)
    {
        // CR 601.2f — a card to discard, or else the mana joins the total cost.
        return caster != null;
    }

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        if (ChosenOption != 1 && ChosenDiscard.DiscardChosen(this, caster) is { } discarded)
        {
            Discarded = discarded;
            return true;
        }
        if (ChosenOption == 0) return false; // the discard was chosen and cannot be paid

        // CR 601.2f — the mana joined the total cost (ManaAddedToTotal) and
        // is paid with it, from lands as well as the pool.
        PaidMana = true;
        return true;
    }

    public ManaCost? ManaAddedToTotal(Player caster, ICard? spell) =>
        caster == null ? null
        : ChosenOption switch
        {
            1 => ManaAmount,
            0 => null,
            _ => !AdditionalCostHand.Without(caster, spell).Any() ? ManaAmount : null,
        };

    void ICost.Pay(Player player)
    {
        if (!Pay(player))
            throw new Majik.Core.Domain.Exceptions.InvalidPlayerActionException($"Cannot pay {Description}.");
    }

    /// <summary>CR 601.2b — the two options, in printed order; the player
    /// chooses which is paid, then (for the discard) which card. A chosen mana
    /// option joins the total cost (CR 601.2f).</summary>
    public IReadOnlyList<CostOption> CostOptions { get; } =
        new[] { new CostOption(0, "discard a card"), new CostOption(1, $"pay {ManaAmount.ToBraceString()}", IsMana: true) };

    /// <inheritdoc/>
    public int? ChosenOption { get; private set; }

    /// <inheritdoc/>
    public void ChooseOption(int? index) => ChosenOption = index;

    /// <inheritdoc/>
    public bool CanPayOption(Player caster, ICard? spell, int index) =>
        caster != null && (index != 0 || AdditionalCostHand.Without(caster, spell).Any());
}
