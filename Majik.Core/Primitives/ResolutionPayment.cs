using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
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
/// abilities at that moment (CR 605.3a), with the same rule as every other
/// payment: the offer counts any untapped source
/// (<see cref="ManaPaymentResolver.CanPayWithAnySource"/>, #3783), and the mana
/// is produced through <see cref="ActivationMana.EnsureInPoolAsync(Player, ManaCost, ICard, IPlayerAgent, Game.GameContext, ManaPaymentResolver, CancellationToken)"/>
/// (the attack tax's path): a mana prompt naming the source card, where an
/// empty answer is auto-pay (which never sacrifices a source) and Cancel is
/// "not paid". The cost is neither a spell's nor an ability's, so mana with a
/// spend restriction does not pay it (CR 106.4); hybrid pips are paid as the
/// payer names them.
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
    public static async ValueTask<bool> TryPayAsync(PaymentOffer offer, ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(ctx);
        var payer = offer.Payer;
        if (payer is null || payer.HasLost) return false;

        var mana = offer.Mana ?? ManaCost.Zero;
        var resolver = ResolverFor(payer);
        if (!CanPay(payer, mana, offer.OtherCosts, resolver)) return false;

        var agent = AgentFor(payer, ctx);
        if (agent is null)
        {
            // No seat to ask: the historical posture (pay from the pool if able).
            if (mana.TotalValue > 0 && !new ManaCostCost(mana).CanPay(payer)) return false;
            return PayNow(payer, mana, offer.OtherCosts);
        }

        var game = ctx.Game?.AsSeenBy(payer);
        if (!await agent.ChooseToPayAsync(game, offer, ctx.Ct).ConfigureAwait(false)) return false;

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
                    offer.OtherCosts, payer, offer.Source, agent, game, ctx.Ct).ConfigureAwait(false);
            }
            catch (CastCancelledException)
            {
                return false;
            }
        }

        if (mana.TotalValue > 0)
        {
            var subject = offer.Source ?? (offer.AtStake as ICard) ?? (offer.AtStake as Spells.ISpell)?.Card
                ?? ctx.SourceCard ?? ctx.Source;
            if (subject is not null && game is not null)
            {
                if (!await ActivationMana.EnsureInPoolAsync(payer, mana, subject, agent, game, resolver, ctx.Ct)
                        .ConfigureAwait(false))
                {
                    return false;
                }
            }
            else if (!new ManaCostCost(mana).CanPay(payer))
            {
                // Nothing to name the mana prompt after (a delayed trigger built
                // with no card), or no game to prompt in: the mana is
                // auto-paid, which never sacrifices.
                if (!resolver.TryAutoSelectSources(payer, mana, out var auto, exclude: null, ManaSpendContext.None)) return false;
                resolver.ProduceFor(payer, mana, auto, ManaSpendContext.None);
            }
        }

        return PayNow(payer, mana, offer.OtherCosts);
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
    public static bool CanPay(Player payer, ManaCost mana, IReadOnlyList<ICost> otherCosts, ManaPaymentResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(payer);
        foreach (var c in otherCosts)
        {
            if (!c.CanPay(payer)) return false;
        }
        if (mana.TotalValue == 0) return true;
        return (resolver ?? ResolverFor(payer)).CanPayWithAnySource(payer, mana, ManaSpendContext.None);
    }

    /// <summary>
    /// The agent that answers for <paramref name="payer"/>: the payer's seat,
    /// else (an effect resolved outside a game, with an agent on the context)
    /// the resolving context's agent when the payer controls it.
    /// </summary>
    public static IPlayerAgent? AgentFor(Player payer, ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(ctx);
        return AgentRegistry.Get(payer) ?? (ReferenceEquals(ctx.Controller, payer) ? ctx.Agent : null);
    }

    private static bool PayNow(Player payer, ManaCost mana, IReadOnlyList<ICost> otherCosts)
    {
        var manaCost = new ManaCostCost(mana);
        if (mana.TotalValue > 0 && !manaCost.CanPay(payer)) return false;
        foreach (var c in otherCosts)
        {
            if (!c.CanPay(payer)) return false;
        }
        if (mana.TotalValue > 0) manaCost.Pay(payer);
        var bus = Majik.Core.Events.EventBusRegistry.Get(payer);
        foreach (var c in otherCosts)
        {
            if (c is IBusAwareCost aware && bus is not null) aware.Pay(payer, bus);
            else c.Pay(payer);
        }
        return true;
    }

    private static ManaPaymentResolver ResolverFor(Player payer) =>
        new(Majik.Core.Effects.ContinuousEffectsServiceProvider.Get(payer),
            Majik.Core.Events.EventBusRegistry.Get(payer));
}
