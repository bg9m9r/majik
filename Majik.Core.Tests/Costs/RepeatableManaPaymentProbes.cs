using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Costs;

public sealed class RepeatableManaPaymentProbes
{
    [Fact]
    public void AltarWithTwoCreaturesOffersBlackAndGreen()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Phyrexian Altar");
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Alice, "Grizzly Bears");

        var offered = Offers(game, "{B}{G}");

        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Battlefield);
        game.Alice.ManaPool.Total.Should().Be(0);
        offered.Should().BeTrue();
    }

    [Fact]
    public void TwoAltarsCannotReuseOneCreature()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Phyrexian Altar");
        game.Place(game.Alice, "Phyrexian Altar");
        game.Place(game.Alice, "Grizzly Bears");

        Offers(game, "{B}{G}").Should().BeFalse();
    }

    [Fact]
    public void TwoPrismCountersOfferBlueAndBlack()
    {
        using var game = new TestGame();
        var prism = (Permanent)game.Place(game.Alice, "Pentad Prism");
        prism.Counters.Add(CounterType.Charge, 2);

        var offered = Offers(game, "{U}{B}");

        prism.Counters.Count(CounterType.Charge).Should().Be(2);
        game.Alice.ManaPool.Total.Should().Be(0);
        offered.Should().BeTrue();
    }

    [Fact]
    public void TwoIsletsCannotReuseOneLife()
    {
        using var game = new TestGame();
        game.Alice.SetLifeTotal(1);
        game.Place(game.Alice, "Fiery Islet");
        game.Place(game.Alice, "Fiery Islet");

        var offered = Offers(game, "{U}{R}");

        game.Alice.LifeTotal.Should().Be(1);
        offered.Should().BeFalse();
    }

    [Fact]
    public void WallOfRootsOffersOneGreenWithinItsTurnLimit()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Wall of Roots");

        Offers(game, "{G}").Should().BeTrue();
        Offers(game, "{G}{G}").Should().BeFalse();
    }

    [Theory]
    [InlineData(5503)]
    [InlineData(5512)]
    public void SmallBoardsAgreeWithExhaustiveActivationSequences(int seed)
    {
        var random = new System.Random(seed);
        string[] colors = ["U", "B", "G"];
        for (var sample = 0; sample < 36; sample++)
        {
            using var game = new TestGame();
            var altars = random.Next(3);
            var counters = random.Next(3);
            var bodies = random.Next(3);
            var islets = random.Next(3);
            var life = random.Next(1, 3);
            var elves = random.Next(2) != 0;
            var wall = random.Next(2) != 0;
            var spell = Enumerable.Range(0, random.Next(1, 5)).Select(_ => colors[random.Next(colors.Length)]).ToArray();
            game.Alice.SetLifeTotal(life);
            for (var i = 0; i < altars; i++) game.Place(game.Alice, "Phyrexian Altar");
            for (var i = 0; i < bodies; i++) game.Place(game.Alice, "Grizzly Bears");
            for (var i = 0; i < islets; i++) game.Place(game.Alice, "Fiery Islet");
            if (counters > 0)
                ((Permanent)game.Place(game.Alice, "Pentad Prism")).Counters.Add(CounterType.Charge, counters);
            if (elves) game.Place(game.Alice, "Llanowar Elves");
            if (wall) game.Place(game.Alice, "Wall of Roots");

            var target = spell.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
            var budget = new Dictionary<string, int> { ["U"] = 0, ["B"] = 0, ["G"] = 0 };
            var expected = Try(counters, bodies, islets, life, elves, elves, wall, wall);
            Offers(game, string.Concat(spell)).Should().Be(expected, $"seed {seed}, sample {sample}");

            bool Try(int charge, int bears, int isletsLeft, int lifeLeft,
                bool elfExists, bool elfCanTap, bool wallExists, bool wallCanActivate)
            {
                if (target.All(p => budget[p.Key] >= p.Value)) return true;
                foreach (var color in colors)
                {
                    if (budget[color] >= target.GetValueOrDefault(color)) continue;
                    budget[color]++;
                    var pays =
                        (charge > 0 && Try(charge - 1, bears, isletsLeft, lifeLeft, elfExists, elfCanTap, wallExists, wallCanActivate))
                        || (color == "U" && isletsLeft > 0 && lifeLeft > 0
                            && Try(charge, bears, isletsLeft - 1, lifeLeft - 1, elfExists, elfCanTap, wallExists, wallCanActivate))
                        || (color == "G" && elfExists && elfCanTap
                            && Try(charge, bears, isletsLeft, lifeLeft, true, false, wallExists, wallCanActivate))
                        || (color == "G" && wallExists && wallCanActivate
                            && Try(charge, bears, isletsLeft, lifeLeft, elfExists, elfCanTap, true, false))
                        || (altars > 0 && bears > 0
                            && Try(charge, bears - 1, isletsLeft, lifeLeft, elfExists, elfCanTap, wallExists, wallCanActivate))
                        || (altars > 0 && elfExists
                            && Try(charge, bears, isletsLeft, lifeLeft, false, false, wallExists, wallCanActivate))
                        || (altars > 0 && wallExists
                            && Try(charge, bears, isletsLeft, lifeLeft, elfExists, elfCanTap, false, false));
                    budget[color]--;
                    if (pays) return true;
                }
                return false;
            }
        }
    }

    private static bool Offers(TestGame game, string cost) =>
        Payment.IsPayable(
            TotalCost.OfMana(ManaCost.Parse(cost), ManaSpendContext.None),
            PaymentContext.For(game.Alice));
}
