using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #3973 / #4037 — CR 111.4: a token is a permanent like a card permanent,
/// affected by the same continuous effects and seen by the same triggers.
/// <para>In real games over decks that make tokens, at every permanent's
/// arrival on the battlefield (<see cref="CardMovedEvent"/>), token or card:
/// it reads its characteristics through the game's one layers service
/// (<c>GameFacade.ContinuousEffects</c>), and each of its triggered abilities
/// that works on the battlefield is registered with the game's trigger
/// manager. Before #3973 a token made by a card had no layers service, so a
/// pump, -X/-X or "can't block" on it did nothing.</para>
/// </summary>
[Collection(HandlerHookCollection.Name)]
[Trait("Category", "Guard")]
public sealed class EveryPermanentHasTheGamesServicesTests(ITestOutputHelper output)
{
    /// <summary>
    /// Every game service a card object holds, and what gives it to every
    /// permanent in a game. A new property or field of a service type on a
    /// card class fails <see cref="ACardHoldsOnlyTheServicesListedHere"/>
    /// until it is listed with the place that gives it to tokens too.
    /// </summary>
    private static readonly Dictionary<string, string> ServicesACardHolds = new()
    {
        ["Permanent.ActiveEffects"] = "Zone.JoinTheGamesLayers: every permanent placed on a battlefield in a live game",
    };

    private static bool IsService(Type t) =>
        t.Name.EndsWith("Service", StringComparison.Ordinal)
        || t == typeof(TriggerManager) || t == typeof(Majik.Core.Effects.ReplacementBus) || typeof(IEventBus).IsAssignableFrom(t);

    [Fact]
    public void ACardHoldsOnlyTheServicesListedHere()
    {
        var found = new HashSet<string>();
        foreach (var type in typeof(Card).Assembly.GetTypes().Where(t => typeof(Card).IsAssignableFrom(t)))
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var p in type.GetProperties(all).Where(p => IsService(p.PropertyType)))
                found.Add($"{type.Name}.{p.Name}");
            foreach (var f in type.GetFields(all).Where(f => IsService(f.FieldType) && !f.Name.Contains("k__BackingField")))
                found.Add($"{type.Name}.{f.Name}");
        }
        found.Should().BeEquivalentTo(ServicesACardHolds.Keys,
            "each service a card holds must be given to every permanent a game makes, token or card; list a new one with where tokens get it");
    }

    [Fact]
    public async Task EveryPermanentEnteringTheBattlefield_HasTheGamesLayers_AndItsTriggersRegistered()
    {
        var pairings = new[]
        {
            ("Yawg", "Rhinos"), ("BorosEnergy", "Prowess"), ("Rhinos", "RubyStorm"),
            ("EldraziTron", "Yawg"), ("BorosEnergy", "Affinity"), ("AzoriusBlink", "Affinity"),
            ("Affinity", "BorosEnergy"), ("Prowess", "BorosEnergy"),
        };
        var wrong = new List<string>();
        int tokens = 0, cards = 0;
        for (var i = 0; i < pairings.Length; i++)
        {
            var game = new GateGame(pairings[i].Item1, pairings[i].Item2, i);
            // The trigger manager binds a permanent's triggers in its own
            // handler of the move, so registration is checked at the next
            // event, and the layers service is checked again there.
            var pending = new List<(Permanent P, int Count, string Kind)>();
            await FullGameGateRunner.RunAsync(game, 30, TimeSpan.FromSeconds(90), facade =>
                facade.EventBus.SubscribeAll(ev =>
                {
                    lock (wrong)
                    {
                        foreach (var (p, count, kind) in pending)
                        {
                            if (p.Zone != Majik.Core.Zones.ZoneType.Battlefield || p.ZoneChangeCount != count) continue;
                            // Checked again here: a path that clears or swaps the
                            // service after placing the permanent (in its own
                            // handler of the move) is caught too.
                            if (!ReferenceEquals(p.ActiveEffects, facade.ContinuousEffects))
                                wrong.Add($"{game}: {kind} {p.Name} lost the game's layers service after it entered");
                            foreach (var t in p.Abilities.OfType<ITriggeredAbility>()
                                         .Where(t => t.ActiveZones.Contains(Majik.Core.Zones.ZoneType.Battlefield)))
                            {
                                if (!facade.Triggers.IsRegistered(t))
                                    wrong.Add($"{game}: {kind} {p.Name}'s triggered ability is not registered on the battlefield");
                            }
                        }
                        pending.Clear();
                        if (ev is not CardMovedEvent e || e.ToZone != Majik.Core.Zones.ZoneType.Battlefield || e.Card is not Permanent entered) return;
                        if (entered.Zone != Majik.Core.Zones.ZoneType.Battlefield) return; // gone again before the event
                        if (entered.IsToken) tokens++; else cards++;
                        var what = entered.IsToken ? "token" : "card";
                        if (!ReferenceEquals(entered.ActiveEffects, facade.ContinuousEffects))
                            wrong.Add($"{game}: {what} {entered.Name} entered with {(entered.ActiveEffects is null ? "no" : "another")} layers service");
                        pending.Add((entered, entered.ZoneChangeCount, what));
                    }
                }));
        }

        output.WriteLine($"permanents checked: {tokens} tokens, {cards} cards");
        wrong.Distinct().Should().BeEmpty("a permanent a game makes, token or card, has the game's services (CR 111.4)");
        // A floor, so that the check cannot pass by seeing no token. 19 since
        // #4887 refused Ocelot Pride and Cori-Steel Cutter, which made tokens.
        tokens.Should().BeGreaterThan(10, "the decks made tokens");
    }
}
