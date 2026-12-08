using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4485 — the shared tap cost behind crew, saddle and "tap N untapped ... you
/// control" (CR 702.122a, 702.171a), and what a bot taps for it.
/// </summary>
public class TapChoiceCostTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private Creature Creature(string name, int power, bool sick = false)
    {
        var c = new Creature(name, "{1}", power, power) { HasSummoningSickness = sick };
        c.SetOwner(_alice);
        c.SetController(_alice);
        _game.Place(_alice, c);
        c.HasSummoningSickness = sick;
        return c;
    }

    [Fact]
    public void TheSourceCannotPayForItself_AndATappedCreatureDoesNotCount()
    {
        var vehicle = Creature("Vehicle", 5);
        var tapped = Creature("Tapped", 5);
        tapped.Tap();

        new TapCreaturesWithTotalPowerCost(vehicle, 1).CanPay(_alice).Should().BeFalse();
    }

    [Fact]
    public void ACreatureThatJustArrivedCounts()
    {
        var vehicle = Creature("Vehicle", 5);
        var sick = Creature("Sick", 2, sick: true);
        var cost = new TapCreaturesWithTotalPowerCost(vehicle, 2);

        cost.CanPay(_alice).Should().BeTrue();
        cost.Pay(_alice);

        sick.IsTapped.Should().BeTrue();
    }

    [Fact]
    public void AChoiceThatNoLongerPaysIsIgnored()
    {
        var vehicle = Creature("Vehicle", 5);
        var small = Creature("Small", 1);
        var big = Creature("Big", 3);
        var cost = new TapCreaturesWithTotalPowerCost(vehicle, 3);
        cost.ChooseTapped([small]);

        cost.Pay(_alice);

        big.IsTapped.Should().BeTrue();
        small.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void ABotTapsTheCrewItLosesLeastBy()
    {
        var vehicle = Creature("Vehicle", 5);
        var attacker = Creature("Attacker", 4);
        var sick = Creature("Sick", 2, sick: true);
        var small = Creature("Small", 1);
        var cost = new TapCreaturesWithTotalPowerCost(vehicle, 3);

        TapCostPolicy.TryChoose(
            new ChoiceRequest(ChoiceKind.PickN, "crew", 1, 3, cost.EligibleToTap(_alice).Cast<object>().ToList())
            {
                Tap = cost.Requirement,
            },
            out var answer).Should().BeTrue();

        answer.Should().BeEquivalentTo(new object[] { sick, small });
        answer.Should().NotContain(attacker);
    }
}
