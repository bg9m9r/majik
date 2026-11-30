using FluentAssertions;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4133 — CR 601.2h / 602.2b, in real games with the cards cast: a cost that
/// discards a card or exiles graveyard cards asks the player which ones (the
/// card choice shared with activated discards), offers every eligible card,
/// uses exactly the chosen ones, and Cancel pays nothing (CR 732.1).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // Bitter Triumph: "As an additional cost to cast this spell, discard a card
    // or pay 3 life. Destroy target creature or planeswalker."
    [Fact]
    public async Task BitterTriumph_AsksWhichCardToDiscard_AndDiscardsTheChosenOne()
    {
        var alice = new Seat
        {
            Hand = ["Bitter Triumph", "Grizzly Bears", "Lightning Bolt"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp], Picks = ["Lightning Bolt"],
        };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Bitter Triumph", () => true) { Targets = ["Llanowar Elves"] });

        asked.Should().Contain(a => a.StartsWith("A:Grizzly Bears,Lightning Bolt,") && a.EndsWith("(discard a card or pay 3 life))"),
            "Alice is asked which card to discard, every card in hand offered: " + string.Join(" | ", asked));
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull("the chosen card is discarded");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Hand).Should().NotBeNull("the other stays in hand");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("the spell resolved");
        t.Alice.LifeTotal.Should().Be(20, "a card was discarded, so no life was paid");
    }

    private static readonly string[] SevenCards =
        ["Craw Wurm", "Duress", "Forest", "Lightning Bolt", "Memnite", "Ornithopter", "Swamp"];

    // Abhorrent Oculus: "As an additional cost to cast this spell, exile six
    // cards from your graveyard."
    [Fact]
    public async Task AbhorrentOculus_AsksWhichSixCardsToExile_AndExilesExactlyThose()
    {
        var alice = new Seat
        {
            Hand = ["Abhorrent Oculus"], Graveyard = SevenCards,
            Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island],
            Picks = ["Duress", "Forest", "Lightning Bolt", "Memnite", "Ornithopter", "Swamp"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Abhorrent Oculus", () => true));

        asked.Should().Contain(a => a.StartsWith("A:" + string.Join(",", SevenCards) + " ("),
            "every graveyard card is offered: " + string.Join(" | ", asked));
        t.Find(t.Alice, "Abhorrent Oculus", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Craw Wurm", ZoneType.Graveyard).Should().NotBeNull("the card not chosen stays");
        foreach (var name in alice.Picks)
            t.Find(t.Alice, name, ZoneType.Exile).Should().NotBeNull($"{name} was chosen and is exiled");
    }

    [Fact]
    public async Task AbhorrentOculus_CancelAtTheExilePrompt_ExilesNothing()
    {
        var alice = new Seat
        {
            Hand = ["Abhorrent Oculus"], Graveyard = SevenCards,
            Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island], DeclineChoices = true,
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Abhorrent Oculus", () => true) { Expected = false });

        asked.Should().Contain(a => a.StartsWith("A:" + string.Join(",", SevenCards) + " ("), string.Join(" | ", asked));
        t.Find(t.Alice, "Abhorrent Oculus", ZoneType.Battlefield).Should().BeNull("the cast was cancelled");
        foreach (var name in SevenCards)
            t.Find(t.Alice, name, ZoneType.Graveyard).Should().NotBeNull($"Cancel exiles nothing ({name}, CR 732.1)");
    }

    // Hostile Desert: "{2}, Exile a land card from your graveyard: Hostile
    // Desert becomes a 3/4 Elemental creature until end of turn." An activated
    // ability's graveyard exile asks through the same card choice.
    [Fact]
    public async Task HostileDesert_AsksWhichLandCardToExile_AndExilesTheChosenOne()
    {
        var alice = new Seat
        {
            Battlefield = ["Hostile Desert"], Graveyard = ["Forest", "Memnite", "Swamp"],
            Lands = [CardSubtype.Mountain, CardSubtype.Mountain], Picks = ["Swamp"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Hostile Desert", () => true) { Activate = true, From = ZoneType.Battlefield, Ability = 0 });

        asked.Should().Contain(a => a.StartsWith("A:Forest,Swamp ("),
            "only the land cards are offered: " + string.Join(" | ", asked));
        t.Find(t.Alice, "Swamp", ZoneType.Exile).Should().NotBeNull("the chosen land card is exiled");
        t.Find(t.Alice, "Forest", ZoneType.Graveyard).Should().NotBeNull("the other stays");
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull();
    }
}
