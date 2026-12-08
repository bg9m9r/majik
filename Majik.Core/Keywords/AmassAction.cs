using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.49 — Amass [tribe] N.
/// 1. If the player controls one or more Army creatures, choose one
///    (v1: auto-pick first Army found on battlefield).
/// 2. Otherwise create a 0/0 black [tribe] Army creature token.
/// 3. Put N +1/+1 counters on that creature.
/// </summary>
public static class AmassAction
{
    /// <summary>
    /// Execute Amass [<paramref name="tribe"/>] <paramref name="count"/> for
    /// <paramref name="controller"/>.
    /// Returns the Army creature that received the counters (token or existing).
    /// </summary>
    public static Permanent Apply(
        Player controller,
        int count,
        CardSubtype tribe,
        ZoneService? zones = null)
    {
        if (controller == null) throw new ArgumentNullException(nameof(controller));
        if (count <= 0) throw new ArgumentException("count must be positive", nameof(count));

        // CR 701.49a: if the player controls one or more Army creatures, choose one.
        // v1: auto-pick the first Army creature on the battlefield.
        Permanent? army = controller.Zones.Battlefield.GetCards()
            .Creatures()
            .FirstOrDefault(c => CurrentTypes.HasSubtype(c, CardSubtype.Army));

        // CR 701.49b: otherwise create a 0/0 black [tribe] Army creature token.
        if (army == null)
        {
            // The amass resolve closure is frequently built with a null
            // ZoneService (the single-arg NamedCardFactory.Create path, e.g.
            // Orcish Bowmasters). Resolve the live service from the per-game
            // registry so CreateArmy routes the token onto the battlefield via
            // ZoneService.MoveCardTo → CardMovedEvent, making the token visible
            // to clients. Outside a game scope the registry returns null and
            // CreateArmy falls back to raw AddCard (shape / dispatcher tests).
            zones ??= ZoneServiceRegistry.Get(controller);
            army = TokenFactory.CreateArmy(controller, tribe, zones);
        }

        // CR 701.49c: put N +1/+1 counters on that creature.
        CountersService.Add(army, CounterType.PlusOnePlusOne, count);

        return army;
    }
}
