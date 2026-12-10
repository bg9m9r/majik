using System.Reflection;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// A live game built by <see cref="GameFacade.Create"/> must hand every engine
/// service to every component that takes one. Many constructors take services
/// as optional parameters (so unit harnesses can leave them out); a live
/// composition that forgets one leaves a null that silently switches a rule
/// off (#3644: the turn driver had no replacement bus, so "this turn"
/// replacement and prevention effects never expired).
/// <para>
/// This walks the object graph the facade builds and fails on any null field
/// whose type is an engine service. A field that is legitimately null in a
/// live game is listed in <see cref="Optional"/> with the reason.
/// </para>
/// </summary>
[Trait("Category", "Guard")]
public class LiveCompositionTests
{
    /// <summary>Type-name suffixes that mark an engine service.</summary>
    private static readonly string[] ServiceSuffixes =
    {
        "Service", "Bus", "Manager", "Resolver", "Flow", "Tracker", "Registry",
        "Driver", "Actions", "Stack", "Queue", "Loop", "Validator", "Engine",
    };

    /// <summary>"Declaring type.field" names allowed to be null in a live game.</summary>
    private static readonly Dictionary<string, string> Optional = new()
    {
        ["CombatFlow._attackRestrictions"] =
            "resolved at use from the per-game ambient AttackRestrictionRegistryProvider.Current",
        ["ZoneServiceRegistry.Store.Default"] =
            "no default on purpose: a player outside the game finds no zone service",
        ["ControlPlayerRegistryProvider.Store.Default"] =
            "nothing registers it yet, so take-control does nothing in a game (#4569)",
    };

    private static bool IsService(Type t)
    {
        if (t.Namespace?.StartsWith("Majik.") != true) return false;
        var name = t.IsInterface && t.Name.StartsWith('I') ? t.Name[1..] : t.Name;
        if (t.IsGenericType) name = name[..name.IndexOf('`')];
        return ServiceSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal));
    }

    private static bool Walkable(Type t) =>
        t.Namespace?.StartsWith("Majik.") == true
        && !t.IsValueType
        && !typeof(ICard).IsAssignableFrom(t)
        && t != typeof(Majik.Core.Players.Player);

    [Fact]
    public async Task ALiveGame_GivesEveryComponentEveryEngineService()
    {
        var repo = new EmbeddedCardRepository();
        List<ICard> Deck() => Enumerable.Range(0, 40).Select(_ => (ICard)new Land("Wastes")).ToList();
        var facade = GameFacade.Create("Alice", "Bob", Deck(), Deck(), cardRepo: repo);
        // The full game builds the game and turn drivers; it waits on the
        // first prompt (the mulligan), so the graph is complete and still.
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new Majik.Core.Random.GameRandom(1));
        facade.Driver.Should().NotBeNull();

        var missing = new List<string>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(facade);
        while (queue.Count > 0)
        {
            var obj = queue.Dequeue();
            if (!seen.Add(obj)) continue;
            for (var type = obj.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    var value = field.GetValue(obj);
                    var owner = type.DeclaringType is { } outer ? $"{outer.Name}.{type.Name}" : type.Name;
                    var key = $"{owner}.{field.Name}";
                    if (value is null)
                    {
                        if (IsService(field.FieldType) && !Optional.ContainsKey(key))
                            missing.Add($"{key} ({field.FieldType.Name})");
                        continue;
                    }
                    if (Walkable(value.GetType())) queue.Enqueue(value);
                }
            }
        }

        string.Join("\n", missing).Should().BeEmpty("a live game must wire every engine service it constructs a component with; visited: "
            + string.Join(", ", seen.Select(o => o.GetType().Name).Distinct().OrderBy(n => n)));
    }
}
