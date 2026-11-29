using Majik.Core.Players;

namespace Majik.Core.Rules;

/// <summary>
/// CR 119.4 — the one rule for paying life: a player can pay N life exactly
/// when their life total is N or more. Paying life equal to your life total is
/// allowed, and you lose the game as a state-based action (CR 704.5a). Paying
/// 0 life is always allowed (CR 119.4, 107.1b). Every cost and "you may pay N
/// life" gate in the engine asks this rule; <c>LifePaymentGateGuardTests</c>
/// fails on a new gate that compares the life total itself.
/// </summary>
public static class LifePayment
{
    /// <summary>True when <paramref name="player"/> can pay <paramref name="amount"/> life
    /// (and, for a seat that refuses lethal payments, survives it).</summary>
    public static bool CanPay(Player? player, int amount) =>
        player is not null && (amount <= 0 || player.LifeTotal >= amount)
        && !(player.RefusesLethalLifePayment && IsLethal(player, amount));

    /// <summary>
    /// True when paying <paramref name="amount"/> life leaves
    /// <paramref name="player"/> at 0 or less, so the payment loses the game
    /// (CR 704.5a) unless it wins first. A bot does not make such a payment.
    /// </summary>
    public static bool IsLethal(Player? player, int amount) =>
        player is not null && amount > 0 && player.LifeTotal - amount <= 0;
}
