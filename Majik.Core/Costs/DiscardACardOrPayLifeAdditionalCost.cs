using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, discard a card or pay 3 life."
/// — Bitter Triumph ({1}{B}, Instant). Disjunctive additional cost
/// (CR 601.2f) where the caster picks ONE of the two payment modes at
/// announcement time.
///
/// ## v1 picker policy
/// Sibling shape to <see cref="SacrificeCreatureOrDiscardCardAdditionalCost"/>.
/// v1 deterministic preference: <b>discard a card first</b> when one is
/// available (matches the printed wording's first-mode preference and
/// is the conservative default — paying life risks enabling SBA loss at
/// 1-life scenarios). When the caster's hand is empty but life is
/// sufficient (≥ 3), the pay-life mode is used. <see cref="CanPay"/>
/// is the OR of the two modes — payable so long as EITHER mode is.
///
/// After payment exactly one of <see cref="Discarded"/> or
/// <see cref="PaidLife"/> is set, never both.
///
/// ## Deferred (v1 gaps)
/// - <b>Agent-driven mode choice</b>: v1 picks discard-first when both
///   are payable. Full agent prompt ("would you rather discard a card or
///   pay 3 life?") shares a queue with
///   <see cref="DiscardACardCost"/>'s deferred discard-target prompt.
/// </summary>
public sealed class DiscardACardOrPayLifeAdditionalCost : IAdditionalCost, IChooseCardToDiscardCost, IChooseCostOption
{
    public const int LifeAmount = 3;

    /// <summary>The card the player chose to discard (CR 601.2h).</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public bool PaidLife { get; private set; }

    public string Description => $"discard a card or pay {LifeAmount} life";

    /// <summary>The cards the discard may use: the hand. (Which half is paid
    /// is not yet the player's choice: #4015.)</summary>
    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null || ChosenOption == 1 ? Array.Empty<ICard>() : player.Zones.Hand.GetCards().ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell)
    {
        if (caster == null) return false;
        var hasHandCard = AdditionalCostHand.Without(caster, spell).Any();
        var hasEnoughLife = Majik.Core.Rules.LifePayment.CanPay(caster, LifeAmount);
        return hasHandCard || hasEnoughLife;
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

        if (!Majik.Core.Rules.LifePayment.CanPay(caster, LifeAmount)) return false;
        caster.LoseLife(LifeAmount);
        PaidLife = true;
        if (LifeAmount > 0)
        {
            Events.EventBusRegistry.Get(caster)?.Publish(
                new Events.LifePaidEvent(caster, LifeAmount, wasCost: true));
        }
        return true;
    }

    void ICost.Pay(Player player)
    {
        if (!Pay(player))
            throw new Majik.Core.Domain.Exceptions.InvalidPlayerActionException($"Cannot pay {Description}.");
    }

    /// <summary>CR 601.2b — the two options, in printed order; the player
    /// chooses which is paid, then (for the discard) which card.</summary>
    public IReadOnlyList<CostOption> CostOptions { get; } =
        new[] { new CostOption(0, "discard a card"), new CostOption(1, $"pay {LifeAmount} life") };

    /// <inheritdoc/>
    public int? ChosenOption { get; private set; }

    /// <inheritdoc/>
    public void ChooseOption(int? index) => ChosenOption = index;

    /// <inheritdoc/>
    public bool CanPayOption(Player caster, ICard? spell, int index) =>
        caster != null && (index == 0
            ? AdditionalCostHand.Without(caster, spell).Any()
            : Majik.Core.Rules.LifePayment.CanPay(caster, LifeAmount));
}
