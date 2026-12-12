using System.Text;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.TestSupport;

/// <summary>
/// The game state a reversed action must restore (CR 732.1), as text: equal
/// before and after, and readable when it is not. Life and counters, floating
/// mana, every zone in order (hand and battlefield by identity, CR 402.3),
/// what each permanent carries, the stack and the waiting triggers.
/// </summary>
public static class StateFingerprint
{
    private static readonly ZoneType[] Zones =
    [
        ZoneType.Library, ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard,
        ZoneType.Exile, ZoneType.Stack, ZoneType.Command, ZoneType.Sideboard,
    ];

    public static string Of(IReadOnlyList<Player> players, Majik.Core.Stack.Stack? stack, int pendingTriggers,
        bool includeStackIdentity = false)
    {
        var text = new StringBuilder();
        foreach (var player in players)
        {
            text.Append(player.Name).Append(": life ").Append(player.LifeTotal)
                .Append(", poison ").Append(player.PoisonCounters)
                .Append(", energy ").Append(player.EnergyCounters)
                .Append(", pool [").Append(string.Join(",", player.ManaPool.Units.Select(u => u.ToString()).Order()))
                .AppendLine("]");
            foreach (var zone in Zones)
            {
                var cards = player.Zones.GetZone(zone).GetCards().Select(Card).ToList();
                if (zone is ZoneType.Hand or ZoneType.Battlefield) cards.Sort(StringComparer.Ordinal);
                if (cards.Count > 0) text.Append("  ").Append(zone).Append(": ").AppendLine(string.Join(", ", cards));
            }
        }
        if (stack is not null)
        {
            var entries = stack.GetAll();
            var ids = includeStackIdentity ? stack.GetEntryIds() : null;
            if (ids is not null && ids.Count != entries.Count)
                throw new InvalidOperationException("Stack objects and entry IDs must correspond one-to-one.");
            var descriptions = ids is not null
                ? entries.Select((entry, i) => $"{entry.GetType().Name}#{ids[i]:N} ({entry.Controller.Name})")
                : entries.Select(entry => entry.GetType().Name);
            text.Append("stack: ").AppendLine(string.Join(", ", descriptions));
        }
        return text.Append("waiting triggers: ").Append(pendingTriggers).ToString();
    }

    private static string Card(ICard card)
    {
        var text = new StringBuilder(card.Name).Append('#').Append(card.InstanceId.ToString("N")[..6]);
        if (card is not Permanent permanent || card.Zone != ZoneType.Battlefield) return text.ToString();
        if (permanent.IsTapped) text.Append(" tapped");
        if (permanent.MarkedDamage != 0) text.Append(" damage ").Append(permanent.MarkedDamage);
        foreach (var (type, count) in permanent.Counters.All.Where(c => c.Value != 0).OrderBy(c => c.Key.ToString()))
            text.Append(' ').Append(count).Append(' ').Append(type);
        if (permanent.AttachedTo is { } host) text.Append(" on ").Append(host.Name);
        if (permanent.Controller is { } controller) text.Append(" (").Append(controller.Name).Append(')');
        return text.ToString();
    }
}
