using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4427 — CR 306.5b: a planeswalker enters the battlefield with loyalty
/// counters equal to its printed loyalty. Those counters are "put" on it
/// (CR 122.6), so the counter-placement replacements apply to them
/// (CR 614.1c, 614.12), and its loyalty is the number of them (CR 306.5c).
/// Real games, deck-built cards, through the facade.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class PlaneswalkerEntryLoyaltyInAGameTests
{
    private const string Karn = "Karn, the Great Creator"; // {4}, loyalty 5

    private static readonly string[] FourLands = ["Wastes", "Wastes", "Wastes", "Wastes"];

    [Fact]
    public async Task Planeswalker_EntersWithPrintedLoyaltyCounters()
    {
        var (t, karn, seen) = await CastKarn();

        t.Problems.Should().BeEmpty();
        seen.Should().NotBeEmpty();
        seen.Should().OnlyContain(s => s.Loyalty == 5 && s.Counters == 5,
            "its loyalty is the loyalty counters on it (CR 306.5c)");
        karn.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task Planeswalker_WithDoublingSeason_EntersWithTwiceItsLoyalty_BeforeAnyPriority()
    {
        var (t, karn, seen) = await CastKarn("Doubling Season");

        t.Problems.Should().BeEmpty();
        seen.Should().NotBeEmpty();
        seen[0].Loyalty.Should().Be(10, "Doubling Season doubles the counters it enters with (CR 306.5b, 614.12)");
        seen.Should().OnlyContain(s => s.Loyalty == 10 && s.Counters == 10);
        var snapshot = t.Facade.GetState().Players.Single(p => p.Id == t.Alice.Id)
            .Battlefield.Cards.Single(c => c.InstanceId == karn.InstanceId);
        snapshot.Loyalty.Should().Be(10);
        snapshot.Counters!["Loyalty"].Should().Be(10);
    }

    [Theory]
    [InlineData("Hardened Scales")]     // +1/+1 counters on creatures only
    [InlineData("Winding Constrictor")] // counters on artifacts and creatures only
    [InlineData("Solemnity")]           // names artifacts, creatures, enchantments, lands
    public async Task Planeswalker_ReplacementThatDoesNotNameIt_LeavesItsLoyalty(string permanent)
    {
        var (t, karn, seen) = await CastKarn(permanent);

        t.Problems.Should().BeEmpty();
        seen.Should().NotBeEmpty();
        seen.Should().OnlyContain(s => s.Loyalty == 5);
        karn.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task OpponentsDoublingSeason_DoesNotDoubleYourLoyalty()
    {
        var (t, _, seen) = await CastKarn(null, opponents: "Doubling Season");

        t.Problems.Should().BeEmpty();
        seen.Should().NotBeEmpty();
        seen.Should().OnlyContain(s => s.Loyalty == 5);
    }

    [Fact]
    public async Task LoyaltyCost_IsNotAnEffect_SoDoublingSeasonDoesNotDoubleIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Karn], Battlefield: [.. FourLands, "Doubling Season"]), new Seat());
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, Karn);
        t.DeclineTargets = true; // "up to one target"

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(karn),
            () => new ActivateLoyaltyAbilityCommand(karn.InstanceId,
                karn.EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == 1).Id)));

        t.Problems.Should().BeEmpty();
        karn.Loyalty.Should().Be(11, "a loyalty cost is not an effect (CR 606.4)");
        karn.Counters.Count(CounterType.Loyalty).Should().Be(11);
    }

    [Theory]
    [InlineData(null, 6)]              // 5, plus Spark Double's additional counter
    [InlineData("Doubling Season", 12)]
    public async Task SparkDouble_CopyingAPlaneswalker_EntersWithItsLoyaltyPlusOne(string? doubler, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Spark Double"],
                Battlefield: doubler == null
                    ? [Karn, "Island", "Island", "Island", "Island"]
                    : [Karn, doubler, "Island", "Island", "Island", "Island"]),
            new Seat());
        var copy = (Permanent)t.In(t.Alice, ZoneType.Hand, "Spark Double");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(copy)));

        t.Problems.Should().BeEmpty();
        copy.Zone.Should().Be(ZoneType.Battlefield);
        copy.GetEffectiveLoyalty().Should().Be(expected,
            "the copied loyalty and the additional counter are all counters it enters with (CR 306.5b, 707.2)");
        copy.Counters.Count(CounterType.Loyalty).Should().Be(expected);
    }

    private static async Task<(LiveTable Table, Planeswalker Karn, List<(int Loyalty, int Counters)> Seen)> CastKarn(
        string? permanent = null, string? opponents = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Karn], Battlefield: permanent == null ? FourLands : [.. FourLands, permanent]),
            new Seat(Battlefield: opponents == null ? [] : [opponents]));
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, Karn);
        var seen = new List<(int, int)>();
        t.Observe = _ =>
        {
            if (karn.Zone == ZoneType.Battlefield) seen.Add((karn.Loyalty, karn.Counters.Count(CounterType.Loyalty)));
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(karn)));
        return (t, karn, seen);
    }
}
