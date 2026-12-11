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
/// bots answer on the merits); on yes the payer chooses the permanents and
/// cards the non-mana parts use (which card to discard, which permanents to
/// sacrifice: <c>SacrificeCostPrompt.ChooseForCostsAsync</c>, Cancel being "not
/// paid"), then the mana prompt follows, then the non-mana parts are paid.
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
        var cost = CostOf(payer, mana, offer.OtherCosts, subject?.Name, offer.Spend);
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

        // CR 118.3 / 601.2h — a non-mana part that uses permanents or cards
        // the payer chooses (ward's "discard a card", "sacrifice two nonland
        // permanents", Reality Smasher) asks the payer which ones, through the
        // same prompt an activation's costs use: a bot answers with its
        // policies, a person through their own seat. Asked before the mana so
        // Cancel spends nothing; Cancel is "not paid" and the caller applies
        // the consequence.
        if (game is not null && offer.OtherCosts.Count > 0)
        {
            try
            {
                await Majik.Core.Game.SacrificeCostPrompt.ChooseForCostsAsync(
                    offer.OtherCosts, payer, offer.Source, decisions, game, ctx.Ct).ConfigureAwait(false);
            }
            catch (CastCancelledException)
            {
                return null;
            }
        }

        if (subject is not null && game is not null)
            return await Payment.PayAsync(cost, context, subject, decisions, game, ctx.Ct).ConfigureAwait(false);

        // Nothing to name the mana prompt after (a delayed trigger built with
        // no card), or no game to prompt in: paid as the engine proposes,
        // which never sacrifices.
        return Payment.Propose(cost, context) is { } plan
            ? await Payment.ExecuteAsync(cost, plan, context, game, ctx.Ct).ConfigureAwait(false) : null;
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

    /// <summary>
    /// Pay the costs of a "you may [cost]. If you do" whose choice the caller
    /// has made, from the floating mana. True when paid.
    /// </summary>
    public static async ValueTask<bool> PayChosenAsync(ResolutionContext ctx, Player payer, params ICost[] costs)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(payer);
        return (await Payment.PayFromPoolAsync(
            TotalCost.Of(costs, payer, ManaSpendContext.None), PaymentContext.For(payer), ctx.Ct).ConfigureAwait(false)).Paid;
    }

    private static TotalCost CostOf(Player payer, ManaCost mana, IReadOnlyList<ICost> otherCosts, string? what, ManaSpendContext spend) =>
        TotalCost.Of(otherCosts.Prepend(new ManaCostCost(mana)), payer, spend, what);
}
