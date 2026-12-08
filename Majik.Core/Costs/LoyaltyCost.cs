using Majik.Core.Abilities;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// CR 606.4 — the cost of a loyalty ability: loyalty counters put on or removed
/// from its permanent, once a turn (CR 606.3). A cost like any other, so it is
/// paid at CR 601.2h with the rest of the activation (CR 602.2b).
/// </summary>
internal sealed class LoyaltyCost(LoyaltyAbility ability) : ICost
{
    public string Description => $"loyalty {ability.Description}";

    public bool CanPay(Player player) => ability.CanActivate();

    public void Pay(Player player) => ability.PayLoyaltyCost();
}
