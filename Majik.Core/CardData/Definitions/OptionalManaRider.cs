using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Definitions;

/// <summary>
/// CR 601.2b / CR 603.4 — the GENERALIZED optional/reflexive "you may pay
/// {cost}. If you do, …" mana-payment rider on a triggered ability. Wraps an
/// already-materialized effect list in a single gating <see cref="IEffect"/>
/// that, at resolution, prompts the controller's agent yes/no, pays the cost
/// via <see cref="Player.PayMana"/>, and ONLY if the payment succeeds runs the
/// gated effects in printed order. A decline OR an unpayable cost skips the
/// entire "if you do" block (CR 601.2b — an optional cost that can't be paid
/// isn't paid).
///
/// <para>
/// This is the cross-verb generalization of the Obligator-specific payment that
/// was previously baked into <see cref="GainControlEffectDef.OptionalManaCost"/>:
/// it gates ANY effect list, not just <c>gain_control</c>. Target choice still
/// happens as the trigger goes on the stack (CR 603.3d) because the wrapper
/// preserves the gated effects' chosen targets — the wrapper runs each
/// sub-effect with the SAME <see cref="ResolutionContext"/>, so a wrapped
/// targeted effect reads its chosen pick exactly as it would unwrapped.
/// </para>
///
/// <para>
/// {C} (CR 107.4c colorless pip) is a real payable unit: <c>{1}{C}</c> demands
/// one generic plus one COLORLESS mana, and the colorless pip can be paid only
/// from a colorless source (<see cref="ManaPool.Colorless"/>, CR 106.1b) — a
/// plain {2} no longer satisfies it. ({S} snow still folds to generic.)
/// </para>
/// </summary>
internal static class OptionalManaRider
{
    // "... you may pay {cost}. If you do, <what the payment buys>."
    private static readonly System.Text.RegularExpressions.Regex IfYouDo = new(
        @"you may pay [^.]*\.\s*If you do,\s*(?<b>[^.]+)\.",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// What the payment buys, as the card prints it after "If you do,", so the
    /// payer's question says it ("pay {1}{C} to gain control of target creature
    /// until end of turn, untap that creature, and it gains haste until end of
    /// turn?"). Falls back to naming the card's effect when the text has no
    /// such clause.
    /// </summary>
    internal static string WhatItBuys(string cardName)
    {
        string text;
        try { text = PrintedCardText.Of(cardName); }
        catch (InvalidOperationException) { return $"have {cardName}'s effect"; }
        var m = IfYouDo.Match(text);
        return m.Success ? m.Groups["b"].Value.Trim() : $"have {cardName}'s effect";
    }

    /// <summary>
    /// Build the gating effect. The returned effect, when resolved, prompts
    /// <paramref name="controller"/>'s agent to pay <paramref name="cost"/>;
    /// on yes + payable it pays and runs <paramref name="gated"/> in order,
    /// otherwise it runs nothing and spends nothing.
    /// </summary>
    internal static IEffect Wrap(
        ICard card, ManaCost cost, IReadOnlyList<IEffect> gated)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(gated);

        var cardName = card.Name;
        return new Effect(
            $"{cardName}: you may pay {cost}; if you do, run {gated.Count} effect(s)",
            async ctx =>
            {
                // CR 601.2b — the optional reflexive payment. Prompt yes/no; on
                // "yes" attempt the {cost} payment via the shared Player.PayMana
                // primitive. A decline OR an unpayable cost skips the ENTIRE "if
                // you do" effect block.
                // Through the one resolution payment (#3952, CR 605.3a): asked
                // only when payable from the pool and untapped sources.
                // CR 109.5, 603.3a — the player who pays is the ability's controller.
                var you = ctx.You(card);
                if (ctx.DecisionsOf(you) is null) return; // no seat: not paid (as before)
                var offer = PaymentOffer.MayPay(you, cost, card, WhatItBuys(cardName), BotIntent.Buff);
                if (!await Majik.Core.Primitives.ResolutionPayment.TryPayAsync(offer, ctx).ConfigureAwait(false)) return;

                // Payment made — run the gated effects in printed order with the
                // live resolution context (so a wrapped targeted effect reads its
                // chosen target from the same ChosenTargets slots, CR 608).
                foreach (var effect in gated)
                {
                    await effect.ExecuteAsync(ctx).ConfigureAwait(false);
                }
            });
    }
}
