using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

public class CounterCancellationSBATests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private StateBasedActions _sba => _game.Services.StateBasedActions;

    [Fact]
    public void PlusOnePlusOne_CancelsMinusOneMinusOne_RemovesPairs()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        bear.Counters.Add(CounterType.PlusOnePlusOne, 3);
        bear.Counters.Add(CounterType.MinusOneMinusOne, 2);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { bear });

        bear.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        bear.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0);
        bear.Power.Should().Be(3); // 2 base + 1 net counter
    }

    [Fact]
    public void MinusOneMinusOne_LethalToZeroToughness_KillsCreature()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        bear.Counters.Add(CounterType.MinusOneMinusOne, 2);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { bear });

        bear.Zone.Should().Be(ZoneType.Graveyard); // toughness 0 → dies
    }
}
