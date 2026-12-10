namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2h — an additional cost whose payment can take a permanent off the
/// battlefield (sacrifice it, return it). Costs may be paid in any order, and
/// these are paid last, so a permanent can be tapped for one cost and then
/// sacrificed or returned for another.
/// </summary>
public interface IRemovesPermanentCost
{
}
