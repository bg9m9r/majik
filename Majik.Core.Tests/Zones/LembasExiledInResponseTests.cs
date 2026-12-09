using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #5215 — Lembas is exiled from the graveyard with its "its owner shuffles it
/// into their library" ability on the stack (CR 400.7, 608.2b, 701.24).
/// </summary>
public sealed class LembasExiledInResponseTests
{
    private readonly TestGame _game = new();

    [Fact]
    public async Task ExiledInResponse_ItStaysInExileOnly_AndItsOwnerStillShuffles()
    {
        for (var i = 0; i < 3; i++) _game.Place(_game.Alice, "Forest", ZoneType.Library);
        var lembas = _game.Place(_game.Alice, "Lembas");
        var spellbomb = _game.Place(_game.Bob, "Nihil Spellbomb");
        var shuffles = _game.Record<LibraryShuffledEvent>();

        _game.AddMana(_game.Alice, "2");
        (await _game.ActivateAsync(_game.Alice, lembas.Abilities.OfType<IActivatedAbility>().Single()))
            .Should().BeTrue();
        // Bob answers the trigger: "exile target player's graveyard".
        _game.Script(_game.Bob).QueueTargets([_game.Alice]);
        _game.Script(_game.Bob).QueuePriority(new PriorityAction.ActivateAbility(
            spellbomb.Abilities.OfType<IActivatedAbility>().Single(), [_game.Alice]));
        await _game.ResolveAsync();

        spellbomb.Zone.Should().Be(ZoneType.Graveyard, "Bob's response was made");
        lembas.Zone.Should().Be(ZoneType.Exile);
        _game.Alice.Zones.Exile.GetCards().Should().ContainSingle().Which.Should().BeSameAs(lembas);
        _game.Alice.Zones.Library.GetCards().Should().HaveCount(3).And.NotContain(lembas);
        _game.Alice.Zones.Graveyard.GetCards().Should().NotContain(lembas);
        shuffles.Should().ContainSingle().Which.Player.Should().BeSameAs(_game.Alice);
        _game.Alice.LifeTotal.Should().Be(23, "the Food ability still resolves");
    }
}
