namespace Majik.Core.Payments;

/// <summary>
/// CR 602.2b, 601.2g-h — how an activation is paid, as the dispatcher that
/// asked the player tells <see cref="Services.AbilityActivator"/>: the plan
/// chosen and where it is paid. The activator pays through
/// <see cref="Payment.Execute"/> once the activation is known to be legal.
/// </summary>
/// <param name="Plan">The plan chosen (<see cref="Payment.ChooseAsync"/>).</param>
/// <param name="Context">Who pays, in which game, and the source the ability's
/// own cost taps or sacrifices.</param>
public sealed record ActivationPayment(PaymentPlan Plan, PaymentContext Context)
{
    /// <summary>Called with what <see cref="Payment.Execute"/> did, paid or
    /// not.</summary>
    public Action<PaymentReceipt>? WhenExecuted { get; init; }
}
