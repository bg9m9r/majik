using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// The test side's own table of what pays each mana symbol (CR 107.4), one symbol at a time: a colour by that colour, a
/// hybrid symbol by either half, a Phyrexian one by its colour or 2 life, {S} by one mana of any type from a snow source.
/// A symbol it does not know fails the proof loudly.
/// </summary>
internal static partial class ManaPayment
{
    /// <summary>What pays one symbol: mana (one type to a letter), from a snow source or not, or life.</summary>
    internal sealed record Way(string Mana, bool Snow = false, int Life = 0);

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex SymbolPattern();

    internal static IReadOnlyList<string> Symbols(string cost) => [.. SymbolPattern().Matches(cost).Select(m => m.Groups[1].Value)];

    /// <summary>Every way to pay <paramref name="symbol"/>, in the order its parts are printed.</summary>
    internal static IReadOnlyList<Way> WaysToPay(string symbol, int x)
    {
        if (symbol == "X") return [new(new string('C', x))];
        if (symbol == "S") return [new("C", Snow: true)];
        return [.. symbol.Split('/').Select(part => part switch
        {
            "P" => new Way("", Life: 2),
            "W" or "U" or "B" or "R" or "G" or "C" => new Way(part),
            _ when int.TryParse(part, out var n) => new Way(new string('C', n)),
            _ => throw new InvalidOperationException($"{{{symbol}}} is a mana symbol the pilot's proofs cannot pay."),
        })];
    }

    /// <summary>The most ways a symbol of the cost can be paid: a proof that takes the n-th way of each plays this many games.</summary>
    internal static int Choices(string cost) => Symbols(cost).Select(s => WaysToPay(s, 1).Count).DefaultIfEmpty(1).Max();

    /// <summary>One unit for each mana the cost takes when each symbol is paid in its <paramref name="choice"/>-th way (or its last).</summary>
    internal static (IReadOnlyList<Way> Units, int Life) Pay(string cost, int x, int choice)
    {
        var ways = Symbols(cost).Select(s => WaysToPay(s, x)).Select(w => w[Math.Min(choice, w.Count - 1)]).ToList();
        return ([.. ways.SelectMany(w => w.Mana.Select(m => new Way(m.ToString(), w.Snow)))], ways.Sum(w => w.Life));
    }

    /// <summary>Pools of as much mana as the cost takes that do not pay it: in each, one kind of symbol finds none of the mana it
    /// names (CR 107.4a-h, 118.3). A symbol that generic mana pays has no such pool.</summary>
    internal static IEnumerable<(string Why, IReadOnlyList<Way> Pool)> OfTheWrongKind(string cost, int x)
    {
        var (units, _) = Pay(cost, x, choice: 0);
        var all = units.Count;
        foreach (var symbol in Symbols(cost).Distinct())
        {
            if (symbol is "C") yield return ("{C} and no colorless mana", [.. Enumerable.Repeat(new Way("W"), all)]);
            else if (symbol is "S") yield return ("{S} and no mana from a snow source", [.. Enumerable.Repeat(new Way("C"), all)]);
            else if (WaysToPay(symbol, x).All(w => w.Life > 0 || w.Mana is "W" or "U" or "B" or "R" or "G"))
            {
                // Colorless mana in place of one such symbol: what is left over of it pays no colour.
                var pool = units.ToList();
                pool[pool.FindIndex(u => u.Mana == WaysToPay(symbol, x)[0].Mana)] = new Way("C");
                yield return ($"{{{symbol}}} and colorless mana for it", pool);
            }
        }
    }

    /// <summary>Put the units in the pool. Snow mana is mana a snow object made (CR 106.3, 107.4h).</summary>
    internal static void Add(TestGame game, Player player, IEnumerable<Way> units)
    {
        foreach (var unit in units)
        {
            if (!unit.Snow) { game.AddMana(player, $"{{{unit.Mana}}}"); continue; }
            var producer = game.Place(player, new Artifact("Snow source", "{1}", [CardSupertype.Snow]), ZoneType.Exile);
            player.AddManaToPool(ManaCost.Parse($"{{{unit.Mana}}}"), producer.Ref, ManaDuration.Step);
            player.ManaPool.Units.Any(u => u.Snow).Should().BeTrue("a snow object made the mana (CR 107.4h)");
        }
    }
}
