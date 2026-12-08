using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.Families;

/// <summary>What the families of an instant's or sorcery's whole line share
/// (majik.project#124): which cards they read, and how their games cast.</summary>
internal static class SpellLines
{
    /// <summary>An instant or sorcery card with one face and one printed
    /// line: that line is all the spell does as it resolves, so one game of
    /// the family is the whole card. A card with a second line (a cost, a
    /// scry before the draw, another target) is proved by tests of its own.</summary>
    public static bool IsInstantOrSorcery(CardEntity row) =>
        !row.TypeLine.Contains("//", StringComparison.Ordinal)
        && (row.TypeLine.Contains("Instant", StringComparison.Ordinal) || row.TypeLine.Contains("Sorcery", StringComparison.Ordinal))
        && Majik.Core.Api.Tests.DeckValidation.DeckValidation.Lines(row).Count(l => l.Line > 0) == 1;

    /// <summary>The printed mana cost as mana for a pool ("{1}{R}" is "1R").</summary>
    public static string Mana(string? cost) =>
        (cost ?? "").Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    /// <summary>The card in its owner's hand with the mana of its printed cost in the pool.</summary>
    public static Card InHandWithItsMana(TestGame game, CardEntity row)
    {
        var card = game.Place(game.Alice, row.Name, ZoneType.Hand);
        game.AddMana(game.Alice, Mana(row.ManaCost));
        return card;
    }

    /// <summary>The spell left the stack as it resolved: to its owner's
    /// graveyard (CR 608.2n), unless its own text puts it elsewhere.</summary>
    public static void HasResolved(TestGame game, Card card, CardEntity row)
    {
        game.Services.Stack.GetAll().Should().BeEmpty();
        var text = row.OracleText ?? "";
        var own = text.Contains("exile", StringComparison.OrdinalIgnoreCase) || text.Contains("into its owner's library", StringComparison.Ordinal);
        if (!own) card.Zone.Should().Be(ZoneType.Graveyard, $"{row.Name} is put into its owner's graveyard as it finishes resolving (CR 608.2n)");
        else card.Zone.Should().NotBe(ZoneType.Stack).And.NotBe(ZoneType.Hand);
    }

    /// <summary>The cast was refused: the card is still in the hand and nothing was paid.</summary>
    public static void WasRefused(TestGame game, Card card, bool cast, string because)
    {
        cast.Should().BeFalse(because);
        card.Zone.Should().Be(ZoneType.Hand, because);
        game.Services.Stack.GetAll().OfType<Majik.Core.Spells.ISpell>().Select(s => s.Card).Should().NotContain(card);
    }
}
