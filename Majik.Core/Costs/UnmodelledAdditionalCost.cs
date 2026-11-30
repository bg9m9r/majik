using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// #4014 — a printed additional cost the engine does not model. It can never
/// be paid, so the spell cannot be cast (CR 601.2g) instead of being cast for
/// free. The cost-binding guard lists every card that carries one.
/// </summary>
public sealed class UnmodelledAdditionalCost : IAdditionalCost
{
    public UnmodelledAdditionalCost(string printed) =>
        Description = printed ?? throw new ArgumentNullException(nameof(printed));

    public string Description { get; }

    public bool CanPay(Player caster) => false;

    public bool Pay(Player caster) => false;
}
