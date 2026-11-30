using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3885 review — the Phyrexian choice is the player's and is announced first
/// (CR 601.2b), then the total cost is determined (CR 601.2f):
/// <list type="bullet">
/// <item>the engine never spends a person's life the answer did not name: an
/// answer that needs life for a pip it left to mana is refused with
/// NeedsChoice, and auto-pay is not offered when it would need life;</item>
/// <item>a pip paid with life is not mana, so a minimum (Trinisphere) applies
/// to the mana left, and a tax (Thalia) is paid with mana either way.</item>
/// </list>
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static int BasicsTapped(Table t) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);

    private static List<Majik.Core.Api.Dtos.ManaPaymentViewDto> ManaViews(Table t)
    {
        var views = new List<Majik.Core.Api.Dtos.ManaPaymentViewDto>();
        t.Observe = p => { if (p.ManaPayment is { } m && p.PlayerId == t.Alice.Id) lock (views) views.Add(m); };
        return views;
    }

    [Fact]
    public async Task MutagenicGrowth_WithOnlyAMountain_AutoPayIsNotOffered_AndNoLifeIsSpent()
    {
        var alice = new Seat { Hand = ["Mutagenic Growth"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Mountain], AutoPay = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var views = ManaViews(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Mutagenic Growth", () => true) { Targets = ["Grizzly Bears"], Expected = false });

        views.Should().NotBeEmpty();
        views[0].AutoPayAvailable.Should().BeFalse("auto-pay would need 2 life the player did not name (CR 601.2b)");
        views[0].AutoPayUnavailableReason!.Kind.Should().Be("NeedsChoice");
        views[0].AutoPayUnavailableReason!.Text.Should().Contain("{G/P}");
        t.Alice.LifeTotal.Should().Be(20, "the engine never spends a person's life unasked");
        t.Cast.Should().NotContain("Mutagenic Growth");
    }

    [Fact]
    public async Task MutagenicGrowth_AnEmptyAnswer_WithOnlyAMountain_IsRefused_NeedsChoice()
    {
        // No pips named, no sources: auto-pay pays every pip with mana, and a
        // Mountain has no green.
        var alice = new Seat { Hand = ["Mutagenic Growth"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Mountain], PhyrexianLifePips = [] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Mutagenic Growth", () => true) { Targets = ["Grizzly Bears"], Expected = false });

        t.Prompts.Should().Contain(p => p.StartsWith("A:refused") && p.Contains("{G/P}") && p.Contains("PhyrexianLifePips"),
            "the answer left the pip to mana that cannot pay it: the player names the pips (CR 107.4f, 601.2b)");
        t.Alice.LifeTotal.Should().Be(20);
        t.Find(t.Alice, "Mutagenic Growth", ZoneType.Hand).Should().NotBeNull();
    }

    [Fact]
    public async Task Dismember_NamingOneMountain_AndNoPips_IsRefused_NeedsChoice()
    {
        var alice = new Seat { Hand = ["Dismember"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Craw Wurm"] };
        var t = Build(alice, bob);
        var wurm = t.Find(t.Bob, "Craw Wurm", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Dismember", () => true) { Targets = ["Craw Wurm"], Expected = false });

        t.Prompts.Should().Contain(p => p.StartsWith("A:refused") && p.Contains("{B/P}{B/P}"),
            "one Mountain pays {1}; the two pips need 4 life the player did not name");
        t.Alice.LifeTotal.Should().Be(20, "no life is paid unasked (it was 16 before the review)");
        BasicsTapped(t).Should().Be(0);
        wurm.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData(true, 18)]
    [InlineData(false, 20)]
    public async Task GutShot_UnderTrinisphere_CostsThreeMana_EitherWay(bool payLife, int life)
    {
        var alice = new Seat
        {
            Hand = ["Gut Shot"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain],
            PhyrexianLifePips = payLife ? [0] : [],
        };
        var bob = new Seat { Battlefield = ["Trinisphere"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Gut Shot", () => true) { Targets = ["Bob"] });

        BasicsTapped(t).Should().Be(3,
            "the pip paid with life is announced first (CR 601.2b), then Trinisphere raises the mana to three (CR 601.2f)");
        t.Alice.LifeTotal.Should().Be(life);
        t.Bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task GutShot_UnderTrinisphere_PaidWithLife_IsRefused_WithTwoMountains()
    {
        var alice = new Seat { Hand = ["Gut Shot"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain], PhyrexianLifePips = [0] };
        var bob = new Seat { Battlefield = ["Trinisphere"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Gut Shot", () => true) { Targets = ["Bob"], Expected = false });

        t.Cast.Should().NotContain("Gut Shot", "with its pip paid with life it still costs {3}; two Mountains cannot pay");
        t.Alice.LifeTotal.Should().Be(20);
        BasicsTapped(t).Should().Be(0);
    }

    [Theory]
    [InlineData(true, 1, 18)]
    [InlineData(false, 2, 20)]
    public async Task GutShot_UnderThalia_PaysTheTaxWithMana_EitherWay(bool payLife, int tapped, int life)
    {
        var alice = new Seat { Hand = ["Gut Shot"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain], PhyrexianLifePips = payLife ? [0] : [] };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Gut Shot", () => true) { Targets = ["Bob"] });

        BasicsTapped(t).Should().Be(tapped, "Thalia's {1} is paid with mana; the pip with life or {R} (CR 601.2f)");
        t.Alice.LifeTotal.Should().Be(life);
        t.Bob.LifeTotal.Should().Be(19);
    }
}
