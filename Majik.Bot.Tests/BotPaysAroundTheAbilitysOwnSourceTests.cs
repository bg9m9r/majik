using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4503 — an ability whose cost taps its source is not paid with that source's
/// mana (CR 601.2g-h, 602.2b). The bot named it, then backed out of an
/// activation it had chosen from the offer.
/// </summary>
public sealed class BotPaysAroundTheAbilitysOwnSourceTests
{
    private readonly TestGame _game = new();

    [Fact]
    public async Task CastleLocthwain_IsPaidFromTheOtherSources()
    {
        var alice = _game.Alice;
        var castle = _game.Place(alice, "Castle Locthwain");
        _game.Place(alice, "Swamp");
        _game.Place(alice, "Swamp");
        var petal = _game.Place(alice, "Lotus Petal");
        _game.Place(alice, "Swamp", ZoneType.Library);
        _game.SetAgent(alice, BotSeat.Create(alice, "MonoBlackMidrange", seed: 1));
        var draw = castle.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

        await _game.ActAsync(alice, new PriorityAction.ActivateAbility(draw, []));

        _game.Services.Stack.Count.Should().Be(1, "the ability was activated");
        petal.Zone.Should().Be(ZoneType.Graveyard, "the third mana had to come from the Petal");
    }
}
