using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Simulation;

[Collection(nameof(SandboxMeasurements))]
[Trait("NotAGuard", "opt-in pool measurement")]
public sealed class StackProducerCensusTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Measurement")]
    public void ReportPrintedBuildRoutesAndAbilityCounts()
    {
        if (Environment.GetEnvironmentVariable("MAJIK_FORK_CENSUS") != "1") return;
        using var game = new TestGame(carol: new());
        using var scope = game.Game.EnterScope();
        var cards = EmbeddedCardRepository.Shared;
        var services = game.Services;
        // Use the deck builder's own selector for routes that do not materialize a definition.
        var select = typeof(DeckCardBuilder).GetMethod("SelectBuild", BindingFlags.NonPublic | BindingFlags.Static)!;
        var route = select.ReturnType.GetProperty("Route")!;
        var counts = new Dictionary<string, (int Cards, int ActivatedCards, int Activations, int TriggeredCards, int Triggers)>();

        foreach (var row in cards.Search(null, false, int.MaxValue))
        {
            var built = DeckCardBuilder.Build(row.Name, game.Alice, cards, services.Replacements, services.Effects,
                services.Triggers, services.Zones, services.EventBus, routeThroughNamedFactories: true, services: services);
            string key = built is Card { Definition: not null } ? "Definition" :
                route.GetValue(select.Invoke(null, [DeckCardShellBuilder.Build(row), row, cards, true, true,
                    LandsBuiltByDefinition.BuiltFromTextOnThisFlow]))!.ToString()!;
            int activated = built.Abilities.OfType<IActivatedAbility>().Count();
            int triggered = built.Abilities.OfType<ITriggeredAbility>().Count();
            var n = counts.GetValueOrDefault(key);
            counts[key] = (n.Cards + 1, n.ActivatedCards + (activated > 0 ? 1 : 0), n.Activations + activated,
                n.TriggeredCards + (triggered > 0 ? 1 : 0), n.Triggers + triggered);
        }

        counts.Keys.Should().BeEquivalentTo("Binder", "ContextFactory", "Factory", "FrontFactory", "Definition");
        foreach (var (key, n) in counts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            output.WriteLine($"[FORK-CENSUS] {key}: {n.Cards} cards, {n.ActivatedCards}/{n.Activations} activated, {n.TriggeredCards}/{n.Triggers} triggered");
        output.WriteLine($"[FORK-CENSUS] {counts.Values.Sum(n => n.Cards)} total cards");
    }
}
