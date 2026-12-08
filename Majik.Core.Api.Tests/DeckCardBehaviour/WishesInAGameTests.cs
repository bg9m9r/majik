using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4372 — CR 400.11b, 701.20: the wishes (a card you own from outside the game) in a real game, deck-built:
/// the sideboard is the "outside the game" source, the eligible cards match the card's filter, and the pick
/// is the person's. Karn, the Great Creator's -2 also reaches face-up exile (EldraziTronKarnInAGameTests).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class WishesInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static void Sideboard(LiveTable t, params string[] names) =>
        t.Facade.PopulateSideboard(t.Alice, names.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList());

    [Fact]
    public async Task GlitteringWish_PutsAMulticoloredCardFromTheSideboardIntoTheHand_AndExilesItself()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Glittering Wish"], Battlefield: ["Forest", "Plains"]), new Seat());
        Sideboard(t, "Dismember", "Lightning Helix");
        var wish = t.In(t.Alice, ZoneType.Hand, "Glittering Wish");
        var helix = t.In(t.Alice, ZoneType.Sideboard, "Lightning Helix");
        var dismember = t.In(t.Alice, ZoneType.Sideboard, "Dismember");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(wish)));
        t.Problems.Should().BeEmpty();
        helix.Zone.Should().Be(ZoneType.Hand, "a multicolored card you own from outside the game");
        dismember.Zone.Should().Be(ZoneType.Sideboard, "a mono-colored card is not eligible");
        wish.Zone.Should().Be(ZoneType.Exile, "\"Exile Glittering Wish\"");
    }
}
