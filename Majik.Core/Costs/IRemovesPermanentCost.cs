namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2g-h — an additional cost whose payment can take a permanent off the
/// battlefield (sacrifice it, return it). A cast pays it after the mana:
/// mana abilities are activated before costs are paid, so a land may be tapped
/// for mana and then sacrificed or returned for the same spell. Paid the other
/// way round, the mana would have to come from a card that is no longer a
/// permanent.
/// </summary>
public interface IRemovesPermanentCost
{
}
