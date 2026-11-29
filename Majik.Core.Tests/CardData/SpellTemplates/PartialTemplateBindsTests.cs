using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #3538 guard: a spell is bound fully, by its own definition or a template
/// that accounts for its whole text, or it is listed in
/// <see cref="PartialTemplateBinds"/> (kept castable, reported as partial),
/// or it is not castable. The list is shrink-only: its counts only go down,
/// and a listed spell that is now bound fully must leave it.
/// </summary>
public class PartialTemplateBindsTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    // Shrink-only: lower these as spells leave the list; never raise them.
    private const int UnimplementedCount = 2416;
    private const int ImplementedCount = 39;
    private const int BuiltInDeckCount = 14;

    [Fact]
    public void EverySpellBoundWithTextLeftOver_IsListed_AndEveryListedSpellStillIs()
    {
        var factory = new ScryfallCardFactory(Repo);
        var caster = new Player("Alice", 20);
        var partial = new List<string>();
        foreach (var e in Repo.Search(null, false, int.MaxValue))
        {
            var types = TypeLineParser.Parse(e.TypeLine).Types;
            if (!types.Contains(CardType.Instant) && !types.Contains(CardType.Sorcery)) continue;
            ScryfallCardFactory.SpellDefinitionSource source;
            try { source = factory.LookupSpellDefinitionWithSource(e.Name, caster, _ => null!, card: factory.Create(e.Name, caster)).Source; }
            catch (ArgumentNullException) { continue; } // a factory needing a live game service; covered in a game
            if (source == ScryfallCardFactory.SpellDefinitionSource.PartialTemplate) partial.Add(e.Name);
        }

        var listed = PartialTemplateBinds.UnimplementedNames
            .Concat(PartialTemplateBinds.ImplementedCards.Keys)
            .Concat(PartialTemplateBinds.BuiltInDeckCards.Keys).ToList();
        foreach (var n in listed.Except(partial)) output.WriteLine($"now bound fully or not at all: {n}");
        listed.Except(partial).Should().BeEmpty("a listed spell that is bound fully, or not at all, leaves the list (shrink-only)");
        partial.Except(listed).Should().BeEmpty("only a listed spell is bound by a template that drops part of its text");
    }

    [Fact]
    public void TheListOnlyShrinks_AndEachGroupHoldsWhatItSays()
    {
        PartialTemplateBinds.UnimplementedNames.Count.Should().Be(UnimplementedCount, "lower the count when a spell leaves");
        PartialTemplateBinds.ImplementedCards.Count.Should().Be(ImplementedCount, "lower the count when a card leaves");
        PartialTemplateBinds.BuiltInDeckCards.Count.Should().Be(BuiltInDeckCount, "lower the count when a card leaves");

        PartialTemplateBinds.UnimplementedNames.Where(Repo.IsImplemented)
            .Should().BeEmpty("group (a) holds template-only spells");
        PartialTemplateBinds.ImplementedCards.Keys.Concat(PartialTemplateBinds.BuiltInDeckCards.Keys)
            .Where(n => !Repo.IsImplemented(n)).Should().BeEmpty("groups (b) and (c) hold implemented cards");
        PartialTemplateBinds.ImplementedCards.Values.Concat(PartialTemplateBinds.BuiltInDeckCards.Values)
            .Should().OnlyContain(b => b.Issue > 0 && b.DroppedText.Length > 0, "each names its dropped text and item");
    }
}
