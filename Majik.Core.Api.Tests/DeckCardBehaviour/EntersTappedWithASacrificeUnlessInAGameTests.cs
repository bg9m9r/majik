using Majik.Core.CardData;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4031 — "This land enters tapped." is unconditional even when another
/// sentence of the land says "unless" ("When this land enters, sacrifice it
/// unless you pay {1}."). Each land is played from the hand in a real game
/// (<see cref="LiveTable"/>): it enters tapped (CR 614.1c), and its trigger
/// asks for {1}: paid, it stays; not paid, it is sacrificed (CR 118.12).
/// The class guard is
/// <c>LandRouteClassTests.EveryLandThatPrintsEntersTapped_EntersTapped_WhenPlayed</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class EntersTappedWithASacrificeUnlessInAGameTests
{
    private static async Task<(LiveTable T, ICard Land, bool? EnteredTapped)> Play(string land, bool pay, string[] battlefield)
    {
        var t = LiveTable.Create(new Seat(Hand: [land], Battlefield: battlefield), new Seat());
        t.YesNoAnswer = pay;
        var card = t.In(t.Alice, ZoneType.Hand, land);
        bool? tapped = null;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, card) && e.ToZone == ZoneType.Battlefield && tapped is null)
                tapped = (e.Card as Permanent)?.IsTapped;
        });
        var played = false;
        await t.RunAsync(p =>
        {
            if (played || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            played = true;
            return new PlayLandCommand(card.InstanceId);
        });
        t.Problems.Should().BeEmpty();
        played.Should().BeTrue();
        return (t, card, tapped);
    }

    [Theory]
    [InlineData("Transguild Promenade")]
    [InlineData("Rupture Spire")]
    [InlineData("Gateway Plaza")]
    public async Task ItEntersTapped_AndStays_WhenItsControllerPaysOne(string land)
    {
        var (t, card, enteredTapped) = await Play(land, pay: true, battlefield: ["Wastes"]);

        enteredTapped.Should().BeTrue($"{land} enters tapped (CR 614.1c)");
        card.Zone.Should().Be(ZoneType.Battlefield, "its controller paid {1}");
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Wastes")).IsTapped.Should().BeTrue("the Wastes paid {1}");
    }

    [Theory]
    [InlineData("Transguild Promenade")]
    [InlineData("Rupture Spire")]
    [InlineData("Gateway Plaza")]
    public async Task ItEntersTapped_AndIsSacrificed_WhenItsControllerDoesNotPay(string land)
    {
        var (_, card, enteredTapped) = await Play(land, pay: false, battlefield: ["Wastes"]);

        enteredTapped.Should().BeTrue($"{land} enters tapped (CR 614.1c)");
        card.Zone.Should().Be(ZoneType.Graveyard, "its controller did not pay {1}");
    }

    /// <summary>Every implemented land that prints "If you control two or
    /// more other lands, this land enters tapped." (from the card data).
    /// #4031 reads a qualifier in the enters-tapped sentence only; this
    /// sentence's "If" makes it conditional, so the unconditional binder no
    /// longer applies to it: before #4031 it did, and these lands always
    /// entered tapped.</summary>
    public static TheoryData<string> TwoOrMoreOtherLands()
    {
        var d = new TheoryData<string>();
        var repo = new Majik.Core.CardData.EmbeddedCardRepository();
        foreach (var name in Majik.Core.CardData.ImplementedCardNames.All.OrderBy(n => n, StringComparer.Ordinal))
            if ((repo.GetByName(name)?.OracleText ?? "").Split('\n').Contains("If you control two or more other lands, this land enters tapped."))
                d.Add(name);
        return d;
    }

    [Theory]
    [MemberData(nameof(TwoOrMoreOtherLands))]
    public async Task ItEntersTapped_OnlyWithTwoOrMoreOtherLands(string land)
    {
        (await Play(land, pay: true, battlefield: ["Wastes", "Wastes"])).EnteredTapped
            .Should().BeTrue($"{land} with two other lands enters tapped");
        (await Play(land, pay: true, battlefield: ["Wastes"])).EnteredTapped
            .Should().BeFalse($"{land} with one other land enters untapped");
    }

    [Fact]
    public void TheTwoOrMoreOtherLandsCheck_CoversTheClass() => TwoOrMoreOtherLands().Count.Should().BeGreaterThanOrEqualTo(4);
}
