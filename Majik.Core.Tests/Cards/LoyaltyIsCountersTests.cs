using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4427 — CR 306.5c: loyalty is the loyalty counters on a permanent, and it
/// gets them as it enters through <see cref="EntryCounters"/> (CR 306.5b,
/// 614.12). One store for a real planeswalker and for a permanent carrying a
/// planeswalker body.
/// </summary>
public class LoyaltyIsCountersTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly ReplacementBus _bus = new();
    private readonly ContinuousEffectsService _effects = new();
    private readonly ZoneService _zones;

    public LoyaltyIsCountersTests()
    {
        _zones = new ZoneService(eventBus: null, replacements: _bus);
        _alice.AttachReplacementBus(_bus);
    }

    private Planeswalker Walker(ZoneType zone = ZoneType.Hand)
    {
        var walker = new Planeswalker("Test Walker", "{3}", 4) { Owner = _alice, Controller = _alice };
        _alice.Zones.GetZone(zone).AddCard(walker);
        return walker;
    }

    private void WithDoublingSeason()
    {
        var season = DoublingSeasonFactory.Create(_alice, _bus);
        _alice.Zones.Battlefield.AddCard(season);
    }

    [Fact]
    public void CountersPutOnAPlaneswalker_AreItsLoyalty()
    {
        var walker = Walker();
        _zones.MoveCard(walker, ZoneType.Hand, ZoneType.Battlefield, _alice);

        CountersService.Add(walker, CounterType.Loyalty, 2, _bus);

        walker.Loyalty.Should().Be(6, "proliferate and \"put a loyalty counter\" raise its loyalty (CR 306.5c)");
    }

    [Fact]
    public void AReturningPlaneswalker_EntersWithItsPrintedLoyaltyAgain()
    {
        var walker = Walker();
        _zones.MoveCard(walker, ZoneType.Hand, ZoneType.Battlefield, _alice);
        walker.RemoveLoyalty(3);
        _zones.MoveCard(walker, ZoneType.Battlefield, ZoneType.Graveyard);
        walker.Loyalty.Should().Be(4, "off the battlefield it has its printed loyalty (CR 306.5a)");
        WithDoublingSeason();

        _zones.MoveCard(walker, ZoneType.Graveyard, ZoneType.Battlefield, _alice);

        walker.Loyalty.Should().Be(8);
    }

    [Fact]
    public void TransformToAPlaneswalkerInPlace_PutsNoLoyaltyCounters()
    {
        var ral = RalMonsoonMageFactory.Create(_alice);
        ral.ActiveEffects = _effects;
        _alice.Zones.Battlefield.AddCard(ral);
        WithDoublingSeason();

        ral.MdfcState!.Transform();

        // CR 306.5b is an "enters with" effect; a transform is not an entry
        // (CR 712.18), so it has no counters and loyalty 0 (CR 306.5c).
        ral.GetEffectiveLoyalty().Should().Be(0);
        ral.Counters.Count(CounterType.Loyalty).Should().Be(0);
        ral.IsLoyaltyDead().Should().BeTrue("CR 704.5i puts it into the graveyard");
    }

    [Theory]
    [InlineData(false, 3)]  // 2, plus the additional counter
    [InlineData(true, 6)]
    public void SparkDouble_CopyingATransformedPlaneswalker_EntersWithItsLoyaltyPlusOne(bool doubled, int expected)
    {
        var ral = RalMonsoonMageFactory.Create(_alice);
        ral.ActiveEffects = _effects;
        _alice.Zones.Battlefield.AddCard(ral);
        ral.MdfcState!.Transform();
        if (doubled) WithDoublingSeason();
        var copy = SparkDoubleFactory.Create(_alice, replacements: _bus, effects: _effects);
        _alice.Zones.Hand.AddCard(copy);

        _zones.MoveCard(copy, ZoneType.Hand, ZoneType.Battlefield, _alice);

        copy.GetEffectiveLoyalty().Should().Be(expected, "CR 306.5b, 707.2, 712.8e");
    }

    [Theory]
    [InlineData(false, 5)]  // 4, plus the additional counter
    [InlineData(true, 10)]
    public void SparkDouble_CopyingAPrintedPlaneswalker_EntersWithItsLoyaltyPlusOne(bool doubled, int expected)
    {
        Walker(ZoneType.Battlefield);
        if (doubled) WithDoublingSeason();
        var copy = SparkDoubleFactory.Create(_alice, replacements: _bus, effects: _effects);
        _alice.Zones.Hand.AddCard(copy);

        _zones.MoveCard(copy, ZoneType.Hand, ZoneType.Battlefield, _alice);

        copy.GetEffectiveLoyalty().Should().Be(expected, "CR 306.5b, 707.2: loyalty is a copiable value");
        copy.Counters.Count(CounterType.Loyalty).Should().Be(expected);
    }
}
