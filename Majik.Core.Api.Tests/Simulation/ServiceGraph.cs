using System.Reflection;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Simulation;

namespace Majik.Core.Api.Tests.Simulation;

/// <summary>
/// #4508 — the services of one game and how they hold one another, so that a
/// simulated copy can be compared with the game it copies. Read off the objects
/// by reflection: a new service, or a new reference between two, is covered
/// without being listed.
/// </summary>
internal static class ServiceGraph
{
    /// <summary>Every service a game has (the roster and the card data are not
    /// services: one is the players, the other immutable and shared).</summary>
    private static readonly PropertyInfo[] Services = typeof(GameServices)
        .GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(p => p.Name is not (nameof(GameServices.Players) or nameof(GameServices.Cards)))
        .ToArray();

    /// <summary>
    /// <paramref name="copy"/> has the same set of services as
    /// <paramref name="live"/>, wired the same way, shares none of them, and is
    /// what the cloner maps each live one to.
    /// </summary>
    public static void ShouldMatch(GameServices copy, GameServices live)
    {
        var expected = Of(live, copy);
        expected.Should().Contain("Zones._replacements -> Replacements", "the walk reads the wiring");
        Of(copy, live).Should().Equal(expected, "a copy is wired by the same function as a live game");

        var mapping = new SimServices(copy);
        foreach (var service in Services)
        {
            var mine = service.GetValue(copy)!;
            var theirs = service.GetValue(live)!;
            mine.Should().NotBeSameAs(theirs, $"{service.Name} is the copy's own");
            SimServices.Maps(theirs.GetType()).Should().BeTrue($"the cloner maps {service.Name}");
            mapping.Map(theirs).Should().BeSameAs(mine, $"the cloner maps {service.Name} to the copy's");
        }
        copy.Effects.PlayersProvider!().Should().Equal(copy.Players());
    }

    /// <summary>One line per service (its type) and per reference from one
    /// service to another; a reference into <paramref name="other"/> says so.</summary>
    private static List<string> Of(GameServices game, GameServices other)
    {
        var names = Names(game);
        var foreign = Names(other);
        var lines = new List<string>();
        foreach (var service in Services)
        {
            var value = service.GetValue(game)!;
            lines.Add($"{service.Name}: {value.GetType().Name}");
            Walk(value, service.Name, depth: 0);
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;

        void Walk(object owner, string path, int depth)
        {
            foreach (var field in SimRebinder.Fields(owner.GetType()))
            {
                if (field.GetValue(owner) is not { } held) continue;
                var at = $"{path}.{field.Name}";
                if (names.TryGetValue(held, out var name)) lines.Add($"{at} -> {name}");
                else if (foreign.TryGetValue(held, out var theirs)) lines.Add($"{at} -> THE OTHER GAME'S {theirs}");
                // A helper a service owns (not a card, a player, a list of
                // registrations, a registry's store or a subscription: what a
                // game has registered grows as it runs and is not its wiring).
                else if (depth < 2 && held is not (Card or Player or Delegate or System.Collections.IEnumerable)
                         && held.GetType().Name != "Store"
                         && held.GetType() is { IsClass: true } type && type.Assembly == typeof(GameServices).Assembly)
                    Walk(held, at, depth + 1);
            }
        }
    }

    private static Dictionary<object, string> Names(GameServices game)
    {
        var names = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        foreach (var service in Services) names[service.GetValue(game)!] = service.Name;
        names[game] = nameof(GameServices);
        return names;
    }
}
