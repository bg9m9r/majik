using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #5008 / CR 708.2, 406.3 — a copy of a game knows each face-down object by the
/// id the live game gave it: the views and commands of a copy name it the same
/// way.
/// </summary>
public sealed class FaceDownIdCloneTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void ACopiedGame_KeepsTheIdOfEveryFaceDownObject()
    {
        var alice = _game.Alice;

        var turned = Bear();
        _game.Place(alice, turned, ZoneType.Battlefield);
        turned.MarkFaceDown();

        var manifested = new ManifestedCreature(Bear());
        manifested.ChangeOwner(alice);
        _game.Place(alice, manifested, ZoneType.Battlefield);

        var exiled = Bear();
        _game.Place(alice, exiled, ZoneType.Exile);
        exiled.MarkExiledFaceDown([alice]);

        var cloned = GameStateCloner.Clone(new[] { alice });

        foreach (var live in new Card[] { turned, manifested, exiled })
        {
            var copy = (Card)cloned.CardMap[live.InstanceId];
            copy.Should().NotBeSameAs(live);
            live.FaceDownId.Should().NotBeNull();
            copy.FaceDownId.Should().Be(live.FaceDownId);
        }
    }

    private Creature Bear()
    {
        var bear = new Creature("Bear", manaCost: "{1}{G}", power: 2, toughness: 2);
        bear.ChangeOwner(_game.Alice);
        return bear;
    }
}
