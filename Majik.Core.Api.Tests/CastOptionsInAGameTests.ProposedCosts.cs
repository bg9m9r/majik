using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5147 — CR 601.2b, 118.8, 118.9: a seat that proposes a cast directly does
/// not name its own price. The costs it announces must be ones the card or an
/// effect gives this cast, and a cost the way of casting requires is paid
/// whether or not the proposal names it.
/// </summary>
public partial class CastOptionsInAGameTests
{
    [Theory]
    [InlineData("evoke")]
    [InlineData("overload")]
    [InlineData("pitch")]
    [InlineData("miracle")]
    [InlineData("energy")]
    [InlineData("delve")]
    [InlineData("convoke")]
    [InlineData("discarded")]
    [InlineData("phyrexian")]
    [InlineData("adventure")]
    [InlineData("spectacle")]
    [InlineData("sacrificeLands")]
    public async Task AnAlternativeCostTheCardDoesNotHave_IsRefused(string cost)
    {
        // CR 118.9 — {5}{G}{G}, with no land: only a made-up price could cast it.
        var t = Build([("Craw Wurm", ZoneType.Hand), ("Memnite", ZoneType.Hand), ("Ornithopter", ZoneType.Graveyard)],
            [], [], []);
        var card = t.Find(t.Alice, "Craw Wurm");
        IAlternativeCost alternative = cost switch
        {
            "evoke" => new EvokeAlternativeCost(ManaCost.Zero),
            "overload" => new OverloadAlternativeCost(ManaCost.Zero),
            "pitch" => new PitchAlternativeCost(ManaColor.Green, t.Find(t.Alice, "Memnite"), onlyIfNotYourTurn: false),
            "miracle" => new MiracleAlternativeCost(ManaCost.Zero),
            "energy" => new EnergyAlternativeCost(1),
            "delve" => new DelveAlternativeCost(ManaCost.Zero, []),
            "convoke" => new ConvokeAlternativeCost(ManaCost.Zero),
            "discarded" => new DiscardedThisTurnAlternativeCost("{0}", static _ => 1),
            "phyrexian" => PhyrexianManaAlternativeCost.ForPrintedCost(ManaCost.Parse("{G/P}")),
            "adventure" => new AdventureAlternativeCost(ManaCost.Zero, isSorcerySpeed: false),
            "spectacle" => new SpectacleAlternativeCost(ManaCost.Zero, [t.Bob]),
            _ => new SacrificeTwoLandsAlternativeCost(CardSubtype.Forest),
        };

        await AssertCastRefused(t, card, ZoneType.Hand, alternative);
    }

    [Fact]
    public async Task AnEvokeAtAPriceTheCardDoesNotPrint_IsRefused()
    {
        var t = Build([("Mulldrifter", ZoneType.Hand)], [], [], []);
        var card = t.Find(t.Alice, "Mulldrifter");

        await AssertCastRefused(t, card, ZoneType.Hand, new EvokeAlternativeCost(ManaCost.Zero));
    }

    [Theory]
    [InlineData("Memnite", "{0}")]
    [InlineData("Goblin Bushwhacker", "{0}")]
    public async Task AKickerTheCardDoesNotPrint_IsRefused(string name, string kicker)
    {
        // CR 702.33a — none at all, and the card's own at another price.
        var t = Build([(name, ZoneType.Hand)], [CardSubtype.Mountain, CardSubtype.Mountain], [], []);
        var card = t.Find(t.Alice, name);

        await AssertCastRefused(t, card, ZoneType.Hand,
            additional: [new KickerAdditionalCost(card, ManaCost.Parse(kicker))]);
    }

    [Fact]
    public async Task AKickerPaidTwice_IsRefused()
    {
        var t = Build([("Goblin Bushwhacker", ZoneType.Hand)],
            [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain], [], []);
        var card = t.Find(t.Alice, "Goblin Bushwhacker");
        var kicker = new KickerAdditionalCost(card, ManaCost.Parse("{R}"));

        await AssertCastRefused(t, card, ZoneType.Hand, additional: [kicker, kicker]);
    }

    [Fact]
    public async Task AnAdditionalCostTheSpellDoesNotHave_IsRefused()
    {
        // CR 118.8 — a discard nothing asks for is not the player's to add.
        var t = Build([("Memnite", ZoneType.Hand)], [], [], []);
        var card = t.Find(t.Alice, "Memnite");

        await AssertCastRefused(t, card, ZoneType.Hand, additional: [new DiscardACardAdditionalCost()]);
    }

    [Fact]
    public async Task ASpliceFromACardWithNoSplice_IsRefused()
    {
        // CR 702.47a — the text spliced on is the card's, never the proposal's.
        var t = Build([("Memnite", ZoneType.Hand), ("Ornithopter", ZoneType.Hand)], [], [], []);
        var card = t.Find(t.Alice, "Memnite");
        var splice = new SpliceOntoArcaneCost(card, t.Find(t.Alice, "Ornithopter"), ManaCost.Zero, static _ => []);

        await AssertCastRefused(t, card, ZoneType.Hand, additional: [splice]);
    }

    [Fact]
    public async Task AProposedKickerTheCardPrints_IsStillPaid()
    {
        var t = Build([("Goblin Bushwhacker", ZoneType.Hand)], [CardSubtype.Mountain, CardSubtype.Mountain], [], []);
        var card = t.Find(t.Alice, "Goblin Bushwhacker");

        var result = await Propose(t, card,
            additional: [new KickerAdditionalCost(card, ManaCost.Parse("{R}"))]);

        result.OnStack.Should().BeTrue();
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped);
    }

    [Fact]
    public async Task AProposedFlashbackWithoutItsSacrifice_StillSacrifices()
    {
        // CR 702.34a — "Flashback—Sacrifice a Mountain."
        var t = Build([("Lava Dart", ZoneType.Graveyard)], [CardSubtype.Mountain], [], []);
        var card = t.Find(t.Alice, "Lava Dart");
        var mountain = t.Find(t.Alice, "Mountain");

        var result = await Propose(t, card, new FlashbackAlternativeCost(ManaCost.Zero));

        result.OnStack.Should().BeTrue();
        mountain.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Theory]
    [InlineData("Lava Dart")]      // sacrifice a Mountain
    [InlineData("Battle Screech")] // tap three untapped white creatures
    public async Task AFlashbackWhoseRequiredCostCannotBePaid_IsRefused(string name)
    {
        var t = Build([(name, ZoneType.Graveyard)], [], [], []);
        var card = t.Find(t.Alice, name);

        await AssertCastRefused(t, card, ZoneType.Graveyard, new FlashbackAlternativeCost(ManaCost.Zero));
    }
}
