using Majik.Core.Cards;
using Majik.Core.Payments;
using Majik.Core.Players.Agents;

namespace Majik.Core.Game;

/// <summary>
/// How a cast is paid (CR 601.2f-h), as <see cref="SpellCastFlow.CastAsync"/>
/// is told it: the total cost locked in and the plan the player chose
/// (<see cref="Of"/>, from the dispatcher that asked), or a cost that is only
/// known in the flow and is paid there (<see cref="InFlow"/>, a spell cast
/// without paying its mana cost). The flow pays through
/// <see cref="Payment.Execute"/> either way, at the CR 601.2h step.
/// <para>A cast with none charges no mana: a harness's, never a game's.</para>
/// </summary>
public sealed class CastPayment
{
    private CastPayment(PaymentContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <summary>The total cost locked in before the flow began; null: the
    /// flow computes it.</summary>
    public TotalCost? Cost { get; private init; }

    /// <summary>The plan chosen for <see cref="Cost"/>; null: the flow takes
    /// the engine's proposal, or asks.</summary>
    public PaymentPlan? Plan { get; private init; }

    public PaymentContext Context { get; }

    /// <summary>Called once the cost is paid, with what was spent.</summary>
    public Action<PaymentReceipt>? WhenPaid { get; private init; }

    /// <summary>Pay <paramref name="cost"/> with <paramref name="plan"/>.</summary>
    public static CastPayment Of(TotalCost cost, PaymentPlan plan, PaymentContext context,
        Action<PaymentReceipt>? whenPaid = null) =>
        new(context)
        {
            Cost = cost ?? throw new ArgumentNullException(nameof(cost)),
            Plan = plan ?? throw new ArgumentNullException(nameof(plan)),
            WhenPaid = whenPaid,
        };

    /// <summary>The flow locks the total in and pays it as the engine
    /// proposes; the player is asked only when the engine has no proposal
    /// (a Treasure, #3683).</summary>
    public static CastPayment InFlow(PaymentContext context, Action<PaymentReceipt>? whenPaid = null) =>
        new(context) { WhenPaid = whenPaid };

    /// <summary>
    /// CR 601.2g-h — how <paramref name="cost"/>, the locked-in total of
    /// casting <paramref name="card"/>, is paid: the floating mana when it
    /// pays and no Phyrexian symbol leaves a choice (no prompt: mana floated
    /// for the cast pays it), else the player's answer to the payment prompt.
    /// Nothing is paid here.
    /// </summary>
    /// <exception cref="CastCancelledException">The player cancelled at the
    /// prompt; the cast is rewound (CR 732.1).</exception>
    public static async Task<PaymentPlan> ChooseAsync(TotalCost cost, PaymentContext context, ICard card,
        Guid? stackEntryId, IPlayerAgent agent, GameContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(context);
        if (cost.ManaToPay.PhyrexianPips.Count == 0 && context.Payer.SpendablePool(cost.Spend).CanPay(cost.Match))
            return Payment.Propose(cost, context) ?? PaymentPlan.Empty;
        // An answer that returns the proposal goes on to payment when there
        // is one or nothing can pay (the cast then fails and is reversed,
        // CR 732.1); otherwise it is refused with why.
        var request = new PaymentRequest(cost, context, card, stackEntryId) { UnpayableGoesToPayment = true };
        return await Payment.AskAsync(request, agent, ctx, ct).ConfigureAwait(false) ?? throw new CastCancelledException();
    }
}
