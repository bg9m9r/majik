using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 601.2 / CR 107.3 — <b>resolution-time repeatable optional mana payment</b>
/// primitive: "you may pay {cost} any number of times".
///
/// <para>
/// This is distinct from the <em>cast-time</em> repeatable additional cost
/// (<see cref="Majik.Core.Costs.MultikickerAdditionalCost"/>), whose count is
/// locked in at spell announcement (CR 601.2b) and stamped on the card as
/// <see cref="Card.TimesKicked"/>. That count is consumed by the
/// enters-with-counters <em>replacement</em> (Everflowing Chalice) and is then
/// CLEARED at battlefield entry (<see cref="Majik.Core.Services.ZoneService"/>),
/// so it is already gone by the time a creature's enters-the-battlefield
/// <em>trigger</em> resolves — see the Sea Gate Stormcaller / Goblin Bushwhacker
/// xmldoc gaps.
/// </para>
///
/// <para>
/// Bloodthirsty Adversary's "When this creature enters, you may pay {2}{R} any
/// number of times." is a different mechanic: the repeatable payment happens
/// when the ETB trigger RESOLVES, not as it is cast. There is no cast-time
/// count to read; the number of times paid is decided live, by the controller's
/// agent, during the trigger's resolution. This helper is that loop.
/// </para>
///
/// <para>
/// Each payment is <see cref="ResolutionPayment"/> (#3952): the controller is
/// asked again while they can pay from their pool and untapped mana sources
/// (CR 605.3a), and each "yes" is followed by the mana prompt. The count of
/// payments is returned for the resolving effect to scale on.
/// </para>
/// </summary>
public static class RepeatableManaPayment
{
    /// <summary>
    /// Ask <paramref name="controller"/> to pay <paramref name="perPaymentCost"/>
    /// any number of times; returns how many times it was paid. 0 with no live
    /// game or seat (shape-only resolution).
    /// </summary>
    /// <param name="benefit">What each payment does, for the question
    /// ("put a +1/+1 counter on Bloodthirsty Adversary").</param>
    public static async System.Threading.Tasks.ValueTask<int> PromptAsync(
        Player controller,
        ICard source,
        ManaCost perPaymentCost,
        string benefit,
        Majik.Core.Abilities.ResolutionContext ctx,
        BotIntent intent = BotIntent.Reanimate | BotIntent.Buff,
        int maxPayments = 64)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(perPaymentCost);
        ArgumentNullException.ThrowIfNull(ctx);

        // No live decision surface ⇒ the optional payment is declined (0).
        if (ctx.Game == null || ResolutionPayment.AgentFor(controller, ctx) == null) return 0;

        var offer = PaymentOffer.MayPay(controller, perPaymentCost, source, benefit, intent);
        return await ResolutionPayment.PayRepeatedlyAsync(offer, ctx, maxPayments).ConfigureAwait(false);
    }
}
