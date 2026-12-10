using FluentAssertions;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Majik.TestSupport;

public class SacrificeCreatureCostTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void Pay_MovesCreature_ToGraveyard()
    {
        var bear = new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice };
        _game.Place(_alice, bear);
        var cost = new SacrificeCreatureCost(bear);

        cost.Pay(_alice).Should().BeTrue();

        bear.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(bear);
        _alice.Zones.Graveyard.GetCards().Should().Contain(bear);
    }

    [Fact]
    public void Pay_OpponentControlled_Fails()
    {
        var bear = new Creature("Bear", "1G", 2, 2)
        { Owner = _bob, Controller = _bob };
        _game.Place(_bob, bear);
        var cost = new SacrificeCreatureCost(bear);

        cost.Pay(_alice).Should().BeFalse();
        bear.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void Pay_NotOnBattlefield_Fails()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2)
        { Owner = _alice, Controller = _alice }, ZoneType.Graveyard);
        var cost = new SacrificeCreatureCost(bear);

        cost.Pay(_alice).Should().BeFalse();
    }
}
