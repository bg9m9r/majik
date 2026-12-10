using System.Reflection;
using System.Runtime.CompilerServices;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Mana;

internal static class ManaPoolReaders
{
    // An integral, nonzero difference in slopes closes at least one unit of
    // the initial gap per cycle. Include both sides, even when they reach the
    // pool through a characteristic, plus headroom for literals in legacy effects.
    internal static long ObservationCycles(IEnumerable<Player> players, ContinuousEffectsService effects)
    {
        long cycles = 1000;
        foreach (var effect in effects.RegisteredEffects)
        {
            if (!effect.IsActive()) continue;
            cycles += effect is IDefinedEffect defined
                ? defined.Def.ManaRead.Constants
                : CapturedNumbers(effect, new HashSet<object>(ReferenceEqualityComparer.Instance));
        }

        foreach (var player in players)
        {
            cycles += Math.Abs((long)player.LifeTotal) + player.ManaPool.Total;
            cycles += player.AllCounters.Values.Sum(n => Math.Abs((long)n));
            foreach (var zone in new[] { player.Zones.Battlefield, player.Zones.Hand, player.Zones.Graveyard,
                player.Zones.Library, player.Zones.Command, player.Zones.Exile, player.Zones.Stack })
            {
                cycles += zone.Count;
                foreach (var card in zone.CardsView.OfType<Card>())
                {
                    if (zone.Type == ZoneType.Battlefield && card is Permanent permanent)
                    {
                        cycles += permanent.GetEffectiveManaValue() + Math.Abs((long)permanent.GetEffectivePower())
                            + Math.Abs((long)permanent.GetEffectiveToughness());
                        // Defense and loyalty are counters (CR 310.4b, 306.5c).
                        cycles += permanent.Counters.All.Values.Sum(n => Math.Abs((long)n));
                    }
                    else
                    {
                        cycles += card.ManaCostValue.TotalValue;
                        cycles += card.SuspendTimeCounters ?? 0;
                        if (card is Permanent other)
                        {
                            cycles += other.GetEffectiveLoyalty() ?? 0;
                            cycles += other.Counters.All.Values.Sum(n => Math.Abs((long)n));
                            if (other.PrintedPowerToughness is { } pt)
                                cycles += Math.Abs((long)pt.Power) + Math.Abs((long)pt.Toughness);
                        }
                    }
                }
            }
        }
        return cycles;
    }

    // Legacy effects can close over a number chosen at resolution (CR 611.2b).
    // Read only stored integers and compiler closures, without invoking arbitrary
    // getters or following cards, players or services back through the game.
    private static long CapturedNumbers(object capture, HashSet<object> visited)
    {
        if (!visited.Add(capture)) return 0;
        long total = 0;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public
            | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (var type = capture.GetType(); type != null && type != typeof(ContinuousEffect); type = type.BaseType)
        {
            foreach (var field in type.GetFields(fields))
            {
                if (field.FieldType == typeof(int) || field.FieldType == typeof(int?))
                {
                    if (field.GetValue(capture) is int n) total += Math.Abs((long)n);
                }
                else if (typeof(Delegate).IsAssignableFrom(field.FieldType))
                {
                    if (field.GetValue(capture) is Delegate { Target: { } target }
                        && target.GetType().IsDefined(typeof(CompilerGeneratedAttribute), false))
                        total += CapturedNumbers(target, visited);
                }
                else if (field.FieldType.IsDefined(typeof(CompilerGeneratedAttribute), false)
                    && field.GetValue(capture) is { } closure)
                    total += CapturedNumbers(closure, visited);
            }
        }
        return total;
    }
}
