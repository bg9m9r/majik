using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Definitions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4410 — Kindred is a card type (CR 205.2a, 308). Every card whose printed
/// type line has it carries it, and its subtypes are creature types.
/// </summary>
[Trait("Category", "Guard")]
public class KindredCardTypeTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static IReadOnlyList<CardEntity> KindredRows() =>
        Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(e => e.TypeLine.Split('—')[0].Contains("Kindred", StringComparison.Ordinal))
            .ToList();

    private static IEnumerable<string> PrintedSubtypeWords(CardEntity e) =>
        e.TypeLine.Split('—')[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);

    [Theory]
    [InlineData("Kindred Sorcery — Eldrazi")]
    // The type's former name (CR 308): older data says "Tribal".
    [InlineData("Tribal Sorcery — Eldrazi")]
    public void TypeLine_HasTheKindredCardType(string typeLine)
    {
        var parsed = TypeLineParser.Parse(typeLine);

        parsed.Types.Should().Equal(CardType.Kindred, CardType.Sorcery);
        parsed.Subtypes.Should().Equal(CardSubtype.Eldrazi);
    }

    [Theory]
    [InlineData("Kindred")]
    [InlineData("Tribal")]
    public void CardDefinition_ReadsEitherName(string word)
    {
        var definition = CardDefinitionLoader.FromJson(
            $$"""{ "name": "X", "types": ["Instant", "{{word}}"], "subtypes": ["Goblin"], "manaCost": "{R}" }""");

        var card = CardDefinitionFactory.Build(definition, new Player("Alice", 20));

        card.CardTypes.Should().BeEquivalentTo(new[] { CardType.Instant, CardType.Kindred });
    }

    [Fact]
    public void EveryKindredCard_BuiltFromTheData_HasTheTypeAndItsCreatureTypes()
    {
        var rows = KindredRows();
        rows.Should().NotBeEmpty();
        var repo = new EmbeddedCardRepository();
        var factory = new ScryfallCardFactory(repo);
        var wrong = new List<string>();

        foreach (var row in rows)
        {
            foreach (var (path, card) in new (string, ICard)[]
                     {
                         ("deck shell", DeckCardShellBuilder.Build(row)),
                         ("scryfall", factory.Create(row.Name, new Player("Alice", 20))),
                     })
            {
                if (!card.HasType(CardType.Kindred)) wrong.Add($"{row.Name} ({path}): no Kindred");
                foreach (var word in PrintedSubtypeWords(row))
                {
                    if (!card.Subtypes.Any(s => s.ToString() == word)) wrong.Add($"{row.Name} ({path}): no {word}");
                }
            }
        }

        wrong.Should().BeEmpty();
    }

    [Fact]
    public void EveryImplementedKindredCard_BuiltByItsFactory_HasTheType()
    {
        var implemented = KindredRows().Where(e => ImplementedCardNames.HasRealFactory(e.Name)).ToList();
        implemented.Should().NotBeEmpty();

        var missing = implemented
            .Where(e => !NamedCardFactory.Create(e.Name, new Player("Alice", 20)).HasType(CardType.Kindred))
            .Select(e => e.Name);

        missing.Should().BeEmpty();
    }

    [Fact]
    public void ASubtypeOnAKindredCard_IsACreatureType()
    {
        // CR 308.3 — except the subtypes of its other card type (Equipment, Aura).
        var creatureTypes = KindredRows()
            .SelectMany(PrintedSubtypeWords)
            .Distinct()
            .Where(w => w is not ("Equipment" or "Aura"))
            .Where(w => !CreatureTypes.IsCreatureType(Enum.Parse<CardSubtype>(w)));

        creatureTypes.Should().BeEmpty();
    }

    [Fact]
    public void CardTypeCounts_IncludeKindred()
    {
        var alice = new Player("Alice", 20);
        var tarfire = NamedCardFactory.Create("Tarfire", alice);

        TarmogoyfFactory.CountDistinctCardTypes(new[] { tarfire }).Should().Be(2, "Kindred and Instant (CR 205.2a)");
        NighthawkScavengerFactory.ComputePower(new[] { tarfire }).Should().Be(3, "1 + Kindred and Instant");
    }

    [Fact]
    public void ACardTypeChoice_OffersKindred()
    {
        SerrasEmissaryFactory.ChoosableTypes.Should().BeEquivalentTo(Enum.GetValues<CardType>());
    }

    [Fact]
    public void ProtectionFromKindred_StopsAKindredSource()
    {
        var alice = new Player("Alice", 20);
        var bear = new Creature("Bear", "{1}{G}", 2, 2);
        bear.AddAbility(new ProtectionAbility(SerrasEmissaryFactory.PluralQuality(CardType.Kindred)));

        Protection.IsProtectedFrom(bear, NamedCardFactory.Create("Tarfire", alice)).Should().BeTrue();
        Protection.IsProtectedFrom(bear, NamedCardFactory.Create("Shock", alice)).Should().BeFalse();
    }

    [Theory]
    [InlineData("kindred")]
    [InlineData("nonkindred")]
    public void AHandCardFilter_ReadsKindred(string word)
    {
        var tarfire = NamedCardFactory.Create("Tarfire", new Player("Alice", 20));

        var filter = Majik.Core.CardData.SpellTemplates.Templates.Bespoke.HandCardFilter.Parse(word);

        filter.Should().NotBeNull();
        filter!(tarfire).Should().Be(word == "kindred");
    }

    [Theory]
    // CR 712.8a: a double-faced card's other face adds no type. A row this
    // factory builds as its back face keeps only that type (#3869).
    [InlineData("Beyeen Veil // Beyeen Coast", CardType.Land)]
    [InlineData("Azor's Gateway // Sanctum of the Sun", CardType.Land)]
    [InlineData("Westvale Abbey // Ormendahl, Profane Prince", CardType.Land)]
    // A printed land creature is a creature object, as in the deck builder.
    [InlineData("Dryad Arbor", CardType.Land, CardType.Creature)]
    public void ScryfallFactory_AddsNoTypeFromAnotherFace(string name, params CardType[] types)
    {
        var card = new ScryfallCardFactory(Repo).Create(name, new Player("Alice", 20));

        card.CardTypes.Should().BeEquivalentTo(types);
        if (types.Contains(CardType.Creature)) card.Should().BeOfType<Creature>();
    }
}
