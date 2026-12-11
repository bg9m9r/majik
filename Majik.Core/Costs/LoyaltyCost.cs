using Majik.Core.Abilities;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// CR 606.4 — the cost of a loyalty ability: loyalty counters put on or removed
/// from its permanent, once a turn (CR 606.3). A cost like any other, so it is
/// paid at CR 601.2h with the rest of the activation (CR 602.2b).
/// </summary>
internal sealed class LoyaltyCost(LoyaltyAbility ability, int? x = null) : ICost
{
    internal bool Variable => ability.RemovesVariableLoyalty && x is null;
    internal int MaximumX => ability.Source.GetEffectiveLoyalty() ?? 0;
    internal LoyaltyCost WithX(int chosen) => new(ability, chosen);
    public string Description => ability.RemovesVariableLoyalty ? $"loyalty −{x?.ToString() ?? "X"}" : $"loyalty {ability.Description}";

    public bool CanPay(Player player) => ability.CanActivate(x ?? 0);

    public void Pay(Player player) => ability.PayLoyaltyCost(x ?? 0);
}
