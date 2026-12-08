using System.Diagnostics;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// Issue 3608 — the auto-pay search is bounded: an unpayable cost is
/// answered without searching when the sources plainly cannot reach it, and
/// otherwise the work depends on the cost, not on the size of the board.
/// </summary>
public class ManaPaymentSearchBoundTests
{
    private readonly TestGame _game = new();
    /// <summary>Generous ceiling per call on a CI runner (locally each call
    /// takes under a millisecond: 1,108 states for the unpayable white-blue
    /// cost, 830 for the cost that needs every land); the state counts below
    /// are the precise bound.</summary>
    private const int MaxMillisecondsPerCall = 50;

    private Player _alice => _game.Alice;

    /// <summary>25 lands: one basic of each colour, the ten two-colour pairs,
    /// five three-colour lands and five lands that tap for any colour.</summary>
    private void TwentyFiveLandBoard()
    {
        foreach (var c in new[] { "W", "U", "B", "R", "G" }) Land(c);
        foreach (var pair in new[] { "WU", "UB", "BR", "RG", "GW", "WB", "UR", "BG", "RW", "GU" }) Land(pair);
        foreach (var tri in new[] { "WUB", "UBR", "BRG", "RGW", "GWU" }) Land(tri);
        for (var i = 0; i < 5; i++) Land("WUBRG");
    }

    private Land Land(string colours)
    {
        var land = new Land("Land " + colours);
        land.SetOwner(_alice);
        land.SetController(_alice);
        foreach (var c in colours) land.AddAbility(new ManaAbility(land, _alice, ManaCost.Parse(c.ToString())));
        _game.Place(_alice, land);
        return land;
    }

    private (bool Ok, SourceChoice Payment, long Ms, int States) AutoSelect(string cost)
    {
        var resolver = new ManaPaymentResolver();
        resolver.TryAutoSelectSources(_alice, ManaCost.Parse(cost), out _); // warm up (JIT)
        // Best of five, so a busy test runner does not make it flaky.
        var best = long.MaxValue;
        var ok = false;
        var payment = SourceChoice.Empty;
        for (var run = 0; run < 5; run++)
        {
            var watch = Stopwatch.StartNew();
            ok = resolver.TryAutoSelectSources(_alice, ManaCost.Parse(cost), out payment);
            best = Math.Min(best, watch.ElapsedMilliseconds);
        }
        return (ok, payment, best, ManaPaymentResolver.LastSearchStates);
    }

    [Fact]
    public void UnpayableCost_ThatPassesTheCapacityCheck_IsAnsweredQuickly_WithFewStates()
    {
        TwentyFiveLandBoard();
        // 13 sources can make {W} and 13 can make {U}, 25 sources in all, so
        // every quick capacity check passes; but only 18 sources make either,
        // so 25 white-or-blue pips cannot be paid.
        var cost = new string('W', 13) + new string('U', 12);

        var (ok, _, ms, states) = AutoSelect(cost);

        ok.Should().BeFalse();
        ms.Should().BeLessThan(MaxMillisecondsPerCall);
        // At most (13 + 1) * (12 + 1) states per source.
        states.Should().BeLessThanOrEqualTo(25 * 14 * 13);
    }

    [Fact]
    public void UnpayableCost_BelowCapacity_IsAnsweredWithoutSearching()
    {
        TwentyFiveLandBoard();

        var (ok, _, _, states) = AutoSelect("{26}");

        ok.Should().BeFalse("25 lands make at most 25 mana");
        states.Should().Be(0, "the capacity check answers before any search");
    }

    [Fact]
    public void BarelyPayableCost_UsingEveryLand_IsFoundQuickly()
    {
        TwentyFiveLandBoard();
        // All 25 lands, three of each colour plus ten generic.
        var cost = "{10}" + "WWWUUUBBBRRRGGG";

        var (ok, payment, ms, states) = AutoSelect(cost);

        ok.Should().BeTrue();
        payment.Sources.Should().HaveCount(25);
        ms.Should().BeLessThan(MaxMillisecondsPerCall);
        // At most 4^5 * 11 states per source.
        states.Should().BeLessThanOrEqualTo(25 * 1024 * 11);
    }

    [Fact]
    public void FiveColourCost_OnTheBigBoard_UsesFiveLands()
    {
        TwentyFiveLandBoard();

        var (ok, payment, ms, _) = AutoSelect("{2}{W}{U}{B}{R}{G}");

        ok.Should().BeTrue();
        payment.Sources.Should().HaveCount(7);
        ms.Should().BeLessThan(MaxMillisecondsPerCall);
    }

    [Fact]
    public void HybridCosts_AreAutoPaidByAHalf_PhyrexianCostsWithManaFirst()
    {
        TwentyFiveLandBoard();
        var resolver = new ManaPaymentResolver();

        // CR 107.4e (#3718): one source of either colour.
        resolver.TryAutoSelectSources(_alice, ManaCost.Parse("{W/U}"), out var hybrid).Should().BeTrue();
        hybrid.Sources.Should().HaveCount(1);
        // CR 107.4f (#3885): auto-pay pays a Phyrexian pip with mana when it
        // can; the player can still choose life at the prompt.
        resolver.TryAutoSelectSources(_alice, ManaCost.Parse("{W/P}"), out var phyrexian).Should().BeTrue();
        phyrexian.Sources.Should().HaveCount(1);
        phyrexian.PhyrexianLife.Should().BeEmpty("mana pays the pip, so no life");
    }

    [Fact]
    public void SnowPips_ArePaidAsGeneric()
    {
        Land("W");

        new ManaPaymentResolver().TryAutoSelectSources(_alice, ManaCost.Parse("{S}"), out var payment)
            .Should().BeTrue("{S} is treated as one generic mana");
        payment.Sources.Should().HaveCount(1);
    }
}
