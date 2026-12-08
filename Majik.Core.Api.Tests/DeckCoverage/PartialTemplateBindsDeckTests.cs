using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Core.CardData.SpellTemplates;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCoverage;

/// <summary>
/// #3538 guard: a built-in deck card bound with part of its text dropped is
/// in group (c) of <see cref="PartialTemplateBinds"/>, with its item, and no
/// card in groups (a) or (b) is in a built-in deck.
/// </summary>
public class PartialTemplateBindsDeckTests
{
    private static IReadOnlySet<string> DeckCards() =>
        BotDeckCatalog.AllArchetypes
            .SelectMany(a => BotDeckCatalog.Get(a).Concat(BotDeckCatalog.GetSideboard(a)))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void ListedDeckCards_AreInGroupC_AndOnlyThere()
    {
        var deck = DeckCards();
        PartialTemplateBinds.BuiltInDeckCards.Keys.Should().OnlyContain(n => deck.Contains(n),
            "group (c) holds built-in deck cards");
        PartialTemplateBinds.UnimplementedNames.Concat(PartialTemplateBinds.ImplementedCards.Keys)
            .Where(deck.Contains).Should().BeEmpty("a built-in deck card bound in part goes in group (c), with its item");
    }
}
