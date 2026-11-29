using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3741 guard: a card's own spell definition always wins over a generic text
/// template. A template matches wording, and a card's text can match one that
/// models only part of it (Ephemerate bound "exile target creature" and never
/// returned the creature). Every instant and sorcery whose factory declares a
/// definition must be cast with that definition, through the real lookup.
/// </summary>
public class SpellDefinitionPrecedenceTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Factory definitions a template is still allowed to shadow.
    /// Shrink-only: it is empty, and a name may only be removed.</summary>
    private static readonly HashSet<string> ShadowedAllowed = new(StringComparer.Ordinal);

    /// <summary>Every whole instant or sorcery in the pool with a factory
    /// definition (split-card halves are looked up through their whole card
    /// and are covered by the split-card tests).</summary>
    private static IEnumerable<string> FactoryDefinedSpells() =>
        NamedSpellDefinitions.Names
            .Where(n => Repo.GetByName(n) is { } e
                && TypeLineParser.Parse(e.TypeLine).Types is var types
                && (types.Contains(CardType.Instant) || types.Contains(CardType.Sorcery)))
            .OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public void EveryFactoryDefinedSpell_IsCastWithItsOwnDefinition()
    {
        var factory = new ScryfallCardFactory(Repo);
        var caster = new Player("Alice", 20);
        var shadowed = new List<string>();
        var checkedCount = 0;
        foreach (var name in FactoryDefinedSpells())
        {
            checkedCount++;
            var (_, source) = factory.LookupSpellDefinitionWithSource(
                name, caster, _ => null!, card: factory.Create(name, caster));
            if (source != ScryfallCardFactory.SpellDefinitionSource.Factory) shadowed.Add($"{name}: {source}");
        }

        checkedCount.Should().BeGreaterThan(50, "the pool has many factory-defined spells");
        shadowed.Where(s => !ShadowedAllowed.Contains(s[..s.IndexOf(':')])).Should().BeEmpty(
            "a card's own definition wins over a template (#3741)");
        ShadowedAllowed.Should().BeEmpty("the allowance is shrink-only and starts empty");
    }
}
