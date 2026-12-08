using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.43 — exert, the one entry point of the action.
/// <para>
/// CR 701.43a — "To exert a permanent, you choose to have it not untap during
/// your next untap step."
/// </para>
/// <list type="bullet">
/// <item>"Your" is the player who exerts it: the permanent stays tapped
/// through that player's next untap step and no other player's
/// (<see cref="UntapStepRestrictions.SkipNextUntapStepOf"/>). The effect
/// lasts through that step (CR 611.2b), so it has applied by the time it
/// ends.</item>
/// <item>CR 701.43b — a permanent can be exerted untapped, and more than
/// once: each exertion ends in the same untap step.</item>
/// <item>CR 701.43c — an object that is not on the battlefield can't be
/// exerted. Nothing happens and no event is published: a cost that can't be
/// paid was not paid (CR 118.3).</item>
/// <item>Exerting taps nothing. A creature exerted as it attacks is tapped by
/// the attack (CR 508.1f), not by the exertion.</item>
/// </list>
/// "You may exert this creature as it attacks" is
/// <see cref="ExertAsItAttacksAbility"/> (CR 701.43d).
/// </summary>
public static class ExertAction
{
    /// <summary>
    /// <paramref name="player"/> exerts <paramref name="permanent"/>. Returns
    /// whether it was exerted.
    /// </summary>
    public static bool Exert(Permanent permanent, Player player, IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        ArgumentNullException.ThrowIfNull(player);
        if (permanent.Zone != ZoneType.Battlefield) return false;

        var bus = eventBus ?? player.Bus;
        UntapStepRestrictions.SkipNextUntapStepOf(permanent, player, bus);
        permanent.ExertedThisTurn = true;
        bus?.Publish(new KeywordActionEvent(KeywordActionFamilies.Exert, player, 1, [permanent]));
        return true;
    }
}
