using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// An additional cost whose size is the spell's announced X (CR 601.2b,
/// 601.2f): the cast flow tells it X after X is chosen and before costs are
/// paid.
/// </summary>
public interface IVariableXAdditionalCost : IAdditionalCost
{
    void SetX(int x);
}

/// <summary>
/// "As an additional cost to cast this spell, pay X life." (Toxic Deluge,
/// Vicious Rivalry, Bond of Agony, Fix What's Broken.) CR 119.4: a player can
/// pay X life only if their life total is X or more; paying 0 life is always
/// possible. CR 601.2h: the life is paid with the spell's other costs.
/// </summary>
public sealed class PayXLifeAdditionalCost : IVariableXAdditionalCost
{
    public int X { get; private set; }

    /// <summary>The life actually paid by the last payment.</summary>
    public int Paid { get; private set; }

    public string Description => $"pay {X} life";

    public void SetX(int x)
    {
        if (x < 0) throw new ArgumentOutOfRangeException(nameof(x), "X can't be negative (CR 107.1b).");
        X = x;
    }

    public bool CanPay(Player caster) => Majik.Core.Rules.LifePayment.CanPay(caster, X);

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        Majik.Core.Primitives.Fx.PayLife(caster, X);
        Paid = X;
        return true;
    }
}
