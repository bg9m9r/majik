using FluentAssertions;
using Majik.Core.Cards;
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

    // ---- Activated abilities whose cost exiles graveyard cards (CR 602.2b):
    // the exile is paid as the ability is activated, with the cards the player
    // chooses; Cancel pays nothing; with too few cards it is not offered. ----

    private static readonly string[] FourCards = ["Craw Wurm", "Duress", "Lightning Bolt", "Memnite"];

    // Psychic Frog: "Exile three cards from your graveyard: This creature
    // gains flying until end of turn."
    [Fact]
    public async Task PsychicFrog_AsksWhichThreeCardsToExile_AndExilesExactlyThose()
    {
        var alice = new Seat
        {
            Battlefield = ["Psychic Frog"], Graveyard = FourCards, Picks = ["Duress", "Lightning Bolt", "Memnite"],
        };
        var t = Build(alice, new Seat());
        var asked = SacrificePrompts(t);
        var flewAfterActivating = false;
        var frog = new Step(true, "Psychic Frog", () => true) { Activate = true, From = ZoneType.Battlefield, Ability = 1 };
        var check = new Step(true, "Psychic Frog", () =>
        {
            flewAfterActivating |= t.Find(t.Alice, "Psychic Frog", ZoneType.Battlefield) is { } f
                && Majik.Core.Combat.CombatAbilities.HasFlying((Permanent)f);
            return false;
        }) { Expected = false };

        await Play(t, alice, new Seat(), 1, 0, frog, check);

        asked.Should().Contain(a => a.StartsWith("A:" + string.Join(",", FourCards) + " (") && a.Contains("exile three cards from your graveyard"),
            "every graveyard card is offered: " + string.Join(" | ", asked));
        foreach (var name in alice.Picks)
            t.Find(t.Alice, name, ZoneType.Exile).Should().NotBeNull($"{name} was chosen and is exiled");
        t.Find(t.Alice, "Craw Wurm", ZoneType.Graveyard).Should().NotBeNull("the card not chosen stays");
        flewAfterActivating.Should().BeTrue("the ability resolved: the frog gained flying");
    }

    [Fact]
    public async Task PsychicFrog_CancelAtTheExilePrompt_ExilesNothing()
    {
        var alice = new Seat { Battlefield = ["Psychic Frog"], Graveyard = FourCards, DeclineChoices = true };
        var t = Build(alice, new Seat());
        var asked = SacrificePrompts(t);

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Psychic Frog", () => true) { Activate = true, From = ZoneType.Battlefield, Ability = 1, Expected = false });

        asked.Should().Contain(a => a.StartsWith("A:" + string.Join(",", FourCards) + " ("), string.Join(" | ", asked));
        t.Alice.Zones.Exile.GetCards().Should().BeEmpty("Cancel pays nothing (CR 732.1)");
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo(FourCards);
    }

    [Fact]
    public async Task PsychicFrog_WithTwoGraveyardCards_CannotActivateTheExileAbility()
    {
        var alice = new Seat { Battlefield = ["Psychic Frog"], Graveyard = ["Duress", "Memnite"] };
        var t = Build(alice, new Seat());
        var step = new Step(true, "Psychic Frog", () => true) { Activate = true, From = ZoneType.Battlefield, Ability = 1, Expected = false };

        var done = await Play(t, alice, new Seat(), 1, 0, step);

        done.Should().NotContain(step, "the cost can't be paid, so the ability is not offered (CR 602.2b)");
        t.Alice.Zones.Graveyard.GetCards().Should().HaveCount(2);
    }

    // Grim Lavamancer: "{R}, {T}, Exile two cards from your graveyard: This
    // creature deals 2 damage to any target."
    [Fact]
    public async Task GrimLavamancer_AsksWhichTwoCardsToExile_AndDealsTwo()
    {
        var alice = new Seat
        {
            Battlefield = ["Grim Lavamancer"], Graveyard = FourCards, Lands = [CardSubtype.Mountain],
            Picks = ["Craw Wurm", "Memnite"],
        };
        var t = Build(alice, new Seat());
        var asked = SacrificePrompts(t);

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Grim Lavamancer", () => true) { Activate = true, From = ZoneType.Battlefield, Targets = ["Bob"] });

        asked.Should().Contain(a => a.StartsWith("A:" + string.Join(",", FourCards) + " (") && a.Contains("exile two cards from your graveyard"),
            string.Join(" | ", asked));
        t.Find(t.Alice, "Craw Wurm", ZoneType.Exile).Should().NotBeNull("chosen");
        t.Find(t.Alice, "Memnite", ZoneType.Exile).Should().NotBeNull("chosen");
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo(new[] { "Duress", "Lightning Bolt" });
        t.Bob.LifeTotal.Should().Be(18, "2 damage to Bob");
    }

    [Fact]
    public async Task GrimLavamancer_CancelAtTheExilePrompt_PaysNothing()
    {
        var alice = new Seat
        {
            Battlefield = ["Grim Lavamancer"], Graveyard = FourCards, Lands = [CardSubtype.Mountain], DeclineChoices = true,
        };
        var t = Build(alice, new Seat());
        var asked = SacrificePrompts(t);

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Grim Lavamancer", () => true) { Activate = true, From = ZoneType.Battlefield, Targets = ["Bob"], Expected = false });

        asked.Should().Contain(a => a.StartsWith("A:" + string.Join(",", FourCards) + " ("), string.Join(" | ", asked));
        t.Alice.Zones.Exile.GetCards().Should().BeEmpty("Cancel pays nothing (CR 732.1)");
        ((Permanent)t.Find(t.Alice, "Grim Lavamancer", ZoneType.Battlefield)!).IsTapped.Should().BeFalse("the {T} was not paid");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was spent");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task GrimLavamancer_WithOneGraveyardCard_CannotActivate()
    {
        var alice = new Seat { Battlefield = ["Grim Lavamancer"], Graveyard = ["Duress"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, new Seat());
        var step = new Step(true, "Grim Lavamancer", () => true) { Activate = true, From = ZoneType.Battlefield, Targets = ["Bob"], Expected = false };

        var done = await Play(t, alice, new Seat(), 1, 0, step);

        done.Should().NotContain(step, "the cost can't be paid, so the ability is not offered (CR 602.2b)");
        t.Bob.LifeTotal.Should().Be(20);
        t.Find(t.Alice, "Duress", ZoneType.Graveyard).Should().NotBeNull();
    }

    // Scrapheap Scrounger: "{1}{B}, Exile another creature card from your
    // graveyard: Return this card from your graveyard to the battlefield."
    [Fact]
    public async Task ScrapheapScrounger_FromTheGraveyard_AsksWhichOtherCreatureCard_AndReturns()
    {
        var alice = new Seat
        {
            Graveyard = ["Scrapheap Scrounger", "Grizzly Bears", "Craw Wurm", "Lightning Bolt"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp], Picks = ["Craw Wurm"],
        };
        var t = Build(alice, new Seat());
        var asked = SacrificePrompts(t);

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Scrapheap Scrounger", () => true) { Activate = true, From = ZoneType.Graveyard });

        asked.Should().Contain(a => a.StartsWith("A:Craw Wurm,Grizzly Bears (") && a.Contains("exile another creature card from your graveyard"),
            "only the other creature cards are offered: " + string.Join(" | ", asked));
        t.Find(t.Alice, "Scrapheap Scrounger", ZoneType.Battlefield).Should().NotBeNull("it returned to the battlefield");
        t.Find(t.Alice, "Craw Wurm", ZoneType.Exile).Should().NotBeNull("the chosen card paid the cost");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the other stays");
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
    }

    [Fact]
    public async Task ScrapheapScrounger_CancelAtTheExilePrompt_StaysInTheGraveyard()
    {
        var alice = new Seat
        {
            Graveyard = ["Scrapheap Scrounger", "Grizzly Bears", "Craw Wurm"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp], DeclineChoices = true,
        };
        var t = Build(alice, new Seat());
        var asked = SacrificePrompts(t);

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Scrapheap Scrounger", () => true) { Activate = true, From = ZoneType.Graveyard, Expected = false });

        asked.Should().Contain(a => a.StartsWith("A:Craw Wurm,Grizzly Bears ("), string.Join(" | ", asked));
        t.Alice.Zones.Exile.GetCards().Should().BeEmpty("Cancel pays nothing (CR 732.1)");
        t.Find(t.Alice, "Scrapheap Scrounger", ZoneType.Graveyard).Should().NotBeNull();
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was spent");
    }

    [Fact]
    public async Task ScrapheapScrounger_WithoutAnotherCreatureCard_CannotActivate()
    {
        var alice = new Seat
        {
            Graveyard = ["Scrapheap Scrounger", "Lightning Bolt"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp],
        };
        var t = Build(alice, new Seat());
        var step = new Step(true, "Scrapheap Scrounger", () => true) { Activate = true, From = ZoneType.Graveyard, Expected = false };

        var done = await Play(t, alice, new Seat(), 1, 0, step);

        done.Should().NotContain(step, "it never pays for itself: nothing to exile, so it is not offered (CR 602.2b)");
        t.Find(t.Alice, "Scrapheap Scrounger", ZoneType.Graveyard).Should().NotBeNull();
    }
}
