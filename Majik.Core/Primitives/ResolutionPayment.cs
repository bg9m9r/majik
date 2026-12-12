using Majik.Core.Decisions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 118.3, 605.3a — the one way a player is asked to pay a cost while a
/// spell or ability resolves: "counter target spell unless its controller
/// pays {N}" (Mana Leak, Daze, ward), "pay {N}. If you don't, you lose the
/// game" (the Pacts), "sacrifice ... unless you pay" (echo, Stasis, Gateway
/// Plaza), "you may pay {N}. If you do" (Lightning Rift, Bloodthirsty
/// Adversary).
///
/// <para>
/// The payer may pay from their floating pool and by activating mana
/// abilities at that moment (CR 605.3a), through <see cref="Payment"/> as
/// every cost is: the offer counts any untapped source
/// (<see cref="Payment.IsPayable"/>, #3783), the mana prompt names the source
/// card, where an empty answer is auto-pay (which never sacrifices a source)
/// and Cancel is "not paid". The cost is neither a spell's nor an ability's, so
/// mana with a spend restriction does not pay it (CR 106.4); hybrid pips are
/// paid as the payer names them.
/// </para>
///
/// <para>
/// Flow: a payer who cannot pay is not asked (CR 118.3) and the caller applies
/// the consequence. Otherwise the payer's agent is asked
/// <see cref="IPlayerAgent.ChooseToPayAsync"/> (a person sees a Yes/No; the
/// bots answer on the merits). The payer activates the mana abilities, then chooses
/// the objects for the remaining costs in the live game (CR 605.3a, 601.2g-h).
/// Returns whether the cost was paid.
/// </para>
///
/// <para>
/// With no seat to ask (an effect executed directly by a unit test) the cost is
/// paid when the floating pool and the other parts can pay it, as before. With
/// a seat but no <see cref="ResolutionContext.Game"/> the seat is asked and the
/// mana is auto-paid (there is no game to show a mana prompt in).
/// </para>
/// </summary>
public static class ResolutionPayment
{
    /// <summary>
    /// Ask <paramref name="offer"/>'s payer to pay, and pay. True when paid.
    /// </summary>
    public static async ValueTask<bool> TryPayAsync(PaymentOffer offer, ResolutionContext ctx) =>
        await PayWithReceiptAsync(offer, ctx).ConfigureAwait(false) is { Paid: true };

    /// <summary>Pay while resolving and return the completed payment for instructions that refer
    /// to what paid it (CR 118.12, 608.2h). Null when no payment is attempted.</summary>
    public static async ValueTask<PaymentReceipt?> PayWithReceiptAsync(PaymentOffer offer, ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(ctx);
        var payer = offer.Payer;
        if (payer is null || payer.HasLost) return null;

        var mana = offer.Mana ?? ManaCost.Zero;
        var subject = offer.Source ?? (offer.AtStake as ICard) ?? (offer.AtStake as Spells.ISpell)?.Card
            ?? ctx.SourceCard ?? ctx.Source;
        var context = PaymentContext.For(payer);
        // CR 106.4 — neither a spell's cost nor an ability's: mana with a
        // spend restriction does not pay it.
        var cost = CostOf(payer, mana, offer.OtherCosts, subject?.Name, offer.Spend, subject);
        if (!Payment.IsPayable(cost, context)) return null;

        var decisions = ctx.DecisionsOf(payer);
        // No seat to ask: the historical posture (pay from the pool if able).
        if (decisions is null) return await Payment.PayFromPoolAsync(cost, context, ctx.Ct).ConfigureAwait(false);

        var game = ctx.Game?.AsSeenBy(payer);
        var whether = new YesNo(
            payer,
            new DecisionContext(DecisionReason.PayCost, offer.Question)
            {
                View = game,
                Intent = offer.Intent,
                Source = offer.Source,
            })
        {
            Offer = offer,
        };
        if (!await decisions.Ask(whether, ctx.Ct).ConfigureAwait(false)) return null;

        context = context with { Decisions = decisions };
        try
        {
            if (game is not null && offer.OtherCosts.Count > 0)
                await Majik.Core.Game.SacrificeCostPrompt.ChooseForCostsAsync(
                    offer.OtherCosts.Where(part => !ObjectPayment.ConsumesObjects(part)),
                    payer, subject, decisions, game, ctx.Ct).ConfigureAwait(false);
            if (subject is not null && game is not null)
                return await Payment.PayAsync(cost, context, subject, decisions, game, ctx.Ct).ConfigureAwait(false);

            return Payment.Propose(cost, context) is { } plan
                ? await Payment.ExecuteAsync(cost, plan, context, game, ctx.Ct).ConfigureAwait(false) : null;
        }
        catch (CastCancelledException)
        {
            return null;
        }
    }

    /// <summary>
    /// "Pay {cost} any number of times" (Bloodthirsty Adversary): asks again
    /// after each payment while the payer can pay; returns the number of times paid.
    /// </summary>
    public static async ValueTask<int> PayRepeatedlyAsync(PaymentOffer offer, ResolutionContext ctx, int maxPayments = 64)
    {
        ArgumentNullException.ThrowIfNull(offer);
        var count = 0;
        while (count < maxPayments && await TryPayAsync(offer, ctx).ConfigureAwait(false)) count++;
        return count;
    }

    /// <summary>
    /// CR 118.3 — whether <paramref name="payer"/> could pay: the mana from the
    /// floating pool and any untapped source, and every other part.
    /// </summary>
    public static bool CanPay(Player payer, ManaCost mana, IReadOnlyList<ICost> otherCosts)
    {
        ArgumentNullException.ThrowIfNull(payer);
        return Payment.IsPayable(CostOf(payer, mana, otherCosts, what: null, ManaSpendContext.None), PaymentContext.For(payer));
    }

    private static TotalCost CostOf(Player payer, ManaCost mana, IReadOnlyList<ICost> otherCosts, string? what,
        ManaSpendContext spend, ICard? source = null) =>
        TotalCost.Of(otherCosts.Prepend(new ManaCostCost(mana)), payer, spend, what, source: source);
}
