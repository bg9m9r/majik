using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3880 — Gifts Ungiven ("Search your library for up to four cards with
/// different names and reveal them. Target opponent chooses two of those
/// cards. Put the chosen cards into your graveyard and the rest into your
/// hand.") in a full game with deck-built cards. The target opponent's seat
/// gets one pick of exactly two, through the shared pick-for-another-player
/// step, and the caster's seat does not choose them.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class GiftsUngivenInAFullGameTests
{
    [Fact]
    public async Task Cast_TheTargetOpponentsSeat_PicksTheTwoCardsForTheGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Gifts Ungiven" },
                Battlefield: new[] { "Island", "Island", "Island", "Island" },
                Library: new[] { "Memnite", "Lightning Bolt", "Tarmogoyf", "Ornithopter" }),
            new Seat());
        var gifts = t.In(t.Alice, ZoneType.Hand, "Gifts Ungiven");
        var handBefore = t.Alice.Zones.Hand.GetCards().Where(c => c != gifts).ToList();

        await t.RunAsync(t.InMain(() => gifts.Zone == ZoneType.Hand ? LiveTable.Cast(gifts) : null), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        gifts.Zone.Should().Be(ZoneType.Graveyard, "Gifts Ungiven was cast and resolved");
        var bobsPick = t.Prompts.Where(p => p.PlayerId == t.Bob.Id && p.ChoiceView is { Min: 2, Max: 2 }).ToList();
        bobsPick.Should().ContainSingle("the target opponent picks the two cards in one prompt, through their own seat (CR 113.3)");
        t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.ChoiceView is { Min: 2, Max: 2 }).Should().BeEmpty(
            "the caster does not choose which cards go to the graveyard");

        var binned = t.Alice.Zones.Graveyard.GetCards().Where(c => c != gifts).ToList();
        var gained = t.Alice.Zones.Hand.GetCards().Except(handBefore).ToList();
        binned.Should().HaveCount(2, "the opponent's two picks go to the graveyard");
        gained.Should().HaveCount(2, "the other two revealed cards go to the caster's hand");
        binned.Concat(gained).Select(c => c.Name).Should().OnlyHaveUniqueItems("the four revealed cards have different names");
    }
}
