using Majik.Core.Cards;
using Majik.Core.Payments;
using Majik.Core.Players.Agents;

namespace Majik.Core.Game;

/// <summary>
/// Who decides how a cast is paid (CR 601.2g-h), as
/// <see cref="SpellCastFlow.CastAsync"/> is told it: the player is asked
/// (<see cref="Asked"/>, a cast from priority), or the engine's proposal is
/// taken (<see cref="InFlow"/>, a spell cast while an effect resolves). The
/// total is the flow's own, locked in at CR 601.2f either way.
/// <para>A cast with none charges no mana: a harness's, never a game's.</para>
/// </summary>
public sealed class CastPayment
{
    private CastPayment(PaymentContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public PaymentContext Context { get; }

    /// <summary>The player is asked how the total is paid.</summary>
    public bool AsksPlayer { get; private init; }

    /// <summary>Called once the cost is paid, with what was spent.</summary>
    public Action<PaymentReceipt>? WhenPaid { get; private init; }

    /// <summary>The player pays: from the floating mana when it pays, else as
    /// they answer the payment prompt. Cancel there rewinds the cast.</summary>
    public static CastPayment Asked(PaymentContext context, Action<PaymentReceipt>? whenPaid = null) =>
        new(context) { AsksPlayer = true, WhenPaid = whenPaid };

    /// <summary>Paid as the engine proposes; the player is asked only when the
    /// engine has no proposal (a Treasure, #3683).</summary>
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
        Guid? stackEntryId, IPlayerAgent agent, GameContext ctx, ICollection<ICard>? sacrificed = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(context);
        if (cost.ManaToPay.PhyrexianPips.Count == 0 && context.Payer.SpendablePool(cost.Spend).CanPay(cost.Match))
            return Payment.Propose(cost, context) ?? PaymentPlan.Empty;
        // An answer that returns the proposal goes on to payment when there
        // is one or nothing can pay (the cast then fails and is reversed,
        // CR 732.1); otherwise it is refused with why.
        var request = new PaymentRequest(cost, context, card, stackEntryId) { UnpayableGoesToPayment = true };
        return await Payment.AskAsync(request, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, sacrificed, ct).ConfigureAwait(false) ?? throw new CastCancelledException();
    }
}
