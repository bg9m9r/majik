using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4700 — the three-seat proofs of the playable cards the Legacy and Vintage
/// pool brought in whose text names opponents or each player.
/// </summary>
public class ThreeSeatLegacyCardsTests
{
    private readonly TestGame _game = new(carol: new());

    [Fact]
    [ThreeSeatProof("Veteran Explorer", 1, OpponentWordings.EachPlayer)]
    public async Task VeteranExplorer_EachOfThreePlayersFetchesTwoBasics()
    {
        var players = new[] { _game.Alice, _game.Bob, _game.Carol };
        foreach (var player in players)
        {
            _game.Place(player, "Forest", ZoneType.Library);
            _game.Place(player, "Forest", ZoneType.Library);
        }
        var explorer = _game.Place(_game.Alice, "Veteran Explorer");
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");

        (await _game.CastAsync(_game.Alice, bolt, explorer)).Should().BeTrue();
        await _game.ResolveAsync();

        foreach (var player in players)
        {
            player.Zones.Battlefield.GetCards().Count(c => c.Name == "Forest")
                .Should().Be(2, $"{player.Name} may search too");
        }
    }

    [Fact]
    [ThreeSeatProof("Bridge from Below", 2, OpponentWordings.AnOpponent)]
    public async Task BridgeFromBelow_IsExiledByACreatureOfTheThirdSeat()
    {
        var bridge = _game.Place(_game.Alice, "Bridge from Below", ZoneType.Graveyard);
        var carols = _game.Place(_game.Carol, "Grizzly Bears");
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");

        (await _game.CastAsync(_game.Alice, bolt, carols)).Should().BeTrue();
        await _game.ResolveAsync();

        bridge.Zone.Should().Be(ZoneType.Exile, "Carol is an opponent too");
        _game.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Zombie");
    }
}
