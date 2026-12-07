using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Rules.Sba.Checks;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #3920 — the legend rule's class guard (CR 704.5j). The rule reads the
/// effective Legendary supertype and the effective name, and asks the
/// controller; it covers legendary planeswalkers, so the planeswalker
/// uniqueness check is gone. These guards hold the inventory: every
/// implemented card whose card data says "Legendary" builds legendary, and
/// no state-based action check keeps a legend by itself.
/// </summary>
public class LegendRuleGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Implemented legendary cards that build without the Legendary
    /// supertype. Shrink-only: a fix removes its name.</summary>
    private static readonly HashSet<string> KnownNotLegendary = new(StringComparer.Ordinal);

    [Fact]
    public void EveryImplementedLegendaryCard_BuildsLegendary()
    {
        var legendary = 0;
        var planeswalkers = 0;
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in ImplementedCardNames.All.Order(StringComparer.Ordinal))
        {
            var entity = Repo.GetByName(name);
            // The front face's type line (an MDFC or split card prints "A // B").
            var typeLine = entity?.TypeLine.Split("//")[0] ?? "";
            if (!typeLine.Contains("Legendary", StringComparison.Ordinal)) continue;
            legendary++;
            if (typeLine.Contains("Planeswalker", StringComparison.Ordinal)) planeswalkers++;

            using var scope = CastingRestrictions.PushScope();
            using var activation = ActivatedAbilityRestrictions.PushScope();
            var owner = new Player("Alice");
            var s = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
            var card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
                s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
            if (!card.Supertypes.Contains(CardSupertype.Legendary)) missing.Add(name);
        }

        output.WriteLine($"CLASS implemented legendary cards: {legendary} (planeswalkers {planeswalkers}); built without Legendary: {missing.Count}");
        foreach (var n in missing) output.WriteLine($"NOT LEGENDARY {n}");
        legendary.Should().BeGreaterThan(100, "the inventory reads the card data");
        missing.Except(KnownNotLegendary).Should().BeEmpty("the legend rule (CR 704.5j) reads the Legendary supertype");
        KnownNotLegendary.Except(missing).Should().BeEmpty("a fixed card leaves the shrink-only list");
    }

    /// <summary>The legend rule is the only check that chooses among
    /// permanents, and it asks; the old planeswalker uniqueness check (a
    /// rule removed from the Comprehensive Rules) is not registered.</summary>
    [Fact]
    public void TheDefaultChecks_HaveOneLegendRuleAndNoUniquenessRule()
    {
        var names = StateBasedActions.DefaultChecks().Select(c => c.Name).ToList();
        names.Should().ContainSingle(n => n == "LegendRule");
        names.Should().NotContain(n => n.Contains("Uniqueness"));
        typeof(LegendRuleCheck).Assembly.GetTypes()
            .Where(t => typeof(Majik.Core.Rules.Sba.IStateBasedActionCheck).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => t.Name)
            .Should().NotContain(n => n.Contains("Uniqueness"));
    }
}
