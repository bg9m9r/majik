using Majik.Core.Decisions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.47 — amass [subtype] N, the one entry point of the action.
/// <para>
/// CR 701.47a — "If you don't control an Army creature, create a 0/0 black
/// [subtype] Army creature token. Choose an Army creature you control. Put N
/// +1/+1 counters on that creature. If it isn't a [subtype], it becomes a
/// [subtype] in addition to its other types."
/// </para>
/// <list type="bullet">
/// <item>An Army creature is one that is both right now (CR 613.1d): an
/// animated or type-changed permanent counts, a noncreature Army does not.</item>
/// <item>The token is a token creation like any other (CR 111.1, 614.1a): a
/// token doubler makes two Armies, and the player then chooses one.</item>
/// <item>The choice is the player's when they control more than one.</item>
/// <item>The counters go through the counter funnel, so replacement effects
/// apply and "one or more counters are put on" triggers see them.</item>
/// <item>The added subtype is a continuous effect with no duration (CR 611.2a)
/// on that object; it ends when the Army leaves the battlefield (CR 400.7).</item>
/// <item>CR 701.47b — the player amassed once this is done, "even if some or
/// all of those actions were impossible": the event is published also when no
/// Army could be made or chosen, and for amass 0.</item>
/// </list>
/// </summary>
public static class AmassAction
{
    /// <summary>
    /// <paramref name="player"/> amasses <paramref name="subtype"/>
    /// <paramref name="count"/> (CR 701.47a). Returns the Army the player
    /// chose, "the amassed Army" of the card that asked (CR 701.47c), whether
    /// or not it received counters; null when there was none to choose.
    /// </summary>
    public static async ValueTask<Permanent?> AmassAsync(
        Player player,
        CardSubtype subtype,
        int count,
        IDecisions? decisions = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (count < 0) count = 0;
        var services = player.Game?.Services;

        // "If you don't control an Army creature, create a 0/0 black [subtype]
        // Army creature token."
        if (!ArmiesOf(player).Any())
            TokenFactory.CreateArmy(player, subtype, services?.Zones ?? ZoneServiceRegistry.Get(player));

        // "Choose an Army creature you control."
        var armies = ArmiesOf(player).ToList();
        var army = armies.Count switch
        {
            0 => null,
            1 => armies[0],
            _ => await ChooseAsync(player, armies, decisions, ct).ConfigureAwait(false),
        };

        if (army is not null)
        {
            // "Put N +1/+1 counters on that creature."
            CountersService.Add(army, CounterType.PlusOnePlusOne, count);

            // "If it isn't a [subtype], it becomes a [subtype] in addition to
            // its other types."
            if (army.Zone == ZoneType.Battlefield && !CurrentTypes.HasSubtype(army, subtype)
                && (services?.Effects ?? army.ActiveEffects) is { } effects)
            {
                effects.Register(TypeEffects.AddSubtype(army, subtype));
            }
        }

        // CR 701.47b — amassed, whatever could be done.
        player.Bus?.Publish(new KeywordActionEvent(
            KeywordActionFamilies.Amass, player, count, army is null ? [] : [army]));
        return army;
    }

    /// <summary>The Army creatures <paramref name="player"/> controls (CR 701.47a).</summary>
    public static IEnumerable<Permanent> ArmiesOf(Player player) =>
        player.Zones.Battlefield.GetCards().Creatures().Where(c => CurrentTypes.HasSubtype(c, CardSubtype.Army));

    private static async ValueTask<Permanent> ChooseAsync(
        Player player, List<Permanent> armies, IDecisions? asking, CancellationToken ct)
    {
        var decisions = asking ?? PlayerDecisions.Of(player);
        if (!decisions.IsSeated(player)) return armies[0];
        var picked = await decisions.Ask(new ChooseOne<ICard>(
            player, new DecisionContext(DecisionReason.FromBattlefield) { Intent = BotIntent.Buff }, armies), ct)
            .ConfigureAwait(false);
        return (Permanent)picked!;
    }
}
