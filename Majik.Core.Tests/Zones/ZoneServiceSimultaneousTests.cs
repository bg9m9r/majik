using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #5293 — <see cref="ZoneService.MoveCardsTo"/> and
/// <see cref="ZoneService.Simultaneously"/>: cards that move at the same time
/// are one event (CR 704.3, 603.10a, 613.7m). A move made alone is a batch of
/// one and is announced as before.
/// </summary>
public sealed class ZoneServiceSimultaneousTests
{
    private readonly TestGame _game = new();

    private List<Permanent> Bears(int n) =>
        Enumerable.Range(0, n).Select(_ => (Permanent)_game.Place(_game.Alice, "Grizzly Bears", ZoneType.Battlefield)).ToList();

    [Fact]
    public void MoveCardsTo_AnnouncesEachMove_AsOneEvent_ThenTheBatch()
    {
        var bears = Bears(3);
        var moved = _game.Record<CardMovedEvent>();
        var together = _game.Record<CardsMovedTogetherEvent>();

        _game.Services.Zones.MoveCardsTo(bears.Select(b => new ZoneMove(b, ZoneType.Graveyard)).ToList());

        bears.Should().OnlyContain(b => b.Zone == ZoneType.Graveyard);
        moved.Should().HaveCount(3);
        moved.Select(m => m.Simultaneous).Distinct().Should().ContainSingle().Which.Should().NotBeNull();
        together.Should().ContainSingle().Which.Moves.Moves.Should().Equal(moved);
    }

    /// <summary>#5516 — an event is prepared as a whole: an awaited move that would join
    /// moves already waiting is refused by name, and those moves are still made.</summary>
    [Fact]
    public async Task AnAwaitedMove_CannotJoinASynchronousEvent()
    {
        var bears = Bears(2);
        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(bears[0], ZoneType.Graveyard);
            var mixed = async () => await _game.Services.Zones.MoveCardsToAsync(
                [new ZoneMove(bears[1], ZoneType.Graveyard)], Majik.Core.Abilities.ResolutionContext.Legacy);
            await mixed.Should().ThrowAsync<InvalidOperationException>().WithMessage("*MoveCardsToAsync*CR 101.4*");
        }
        bears[0].Zone.Should().Be(ZoneType.Graveyard);
        bears[1].Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void InsideTheScope_NothingMoves_UntilItEnds()
    {
        var bears = Bears(2);
        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(bears[0], ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(bears[1], ZoneType.Exile);
            bears.Should().OnlyContain(b => b.Zone == ZoneType.Battlefield, "the moves are made together when the scope ends");
        }

        bears[0].Zone.Should().Be(ZoneType.Graveyard);
        bears[1].Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public void ACardMovedTwiceInOneEvent_MovesOnce_TheFirstMoveStanding()
    {
        var bear = Bears(1)[0];
        var moved = _game.Record<CardMovedEvent>();

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(bear, ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(bear, ZoneType.Exile);
        }

        bear.Zone.Should().Be(ZoneType.Graveyard);
        moved.Should().ContainSingle().Which.Simultaneous.Should().BeNull("one move is a batch of one");
    }

    /// <summary>CR 400.7, 704.3 — a card already moving in the event is not
    /// offered to the replacement effects again: a replacement with a side
    /// effect (a token, a prompt) applies once.</summary>
    [Fact]
    public void ACardMovedTwiceInOneEvent_IsOfferedToTheReplacementsOnce()
    {
        var bear = Bears(1)[0];
        var applied = 0;
        _game.Services.Replacements.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, bear) && i.FromZone == ZoneType.Battlefield,
            (i, _) => { applied++; return i; }));

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(bear, ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(bear, ZoneType.Graveyard);
        }

        bear.Zone.Should().Be(ZoneType.Graveyard);
        applied.Should().Be(1, "the second move of a card already moving is not made, so nothing replaces it");
    }

    [Fact]
    public void AMoveMadeAlone_IsABatchOfOne_WithNoBatchEvent()
    {
        var bear = Bears(1)[0];
        var moved = _game.Record<CardMovedEvent>();
        var together = _game.Record<CardsMovedTogetherEvent>();

        _game.Services.Zones.MoveCardTo(bear, ZoneType.Graveyard);

        moved.Should().ContainSingle().Which.Simultaneous.Should().BeNull();
        together.Should().BeEmpty();
    }

    /// <summary>The effects that end with a permanent leaving are looked for
    /// once per event, not once per card that left (performance: a sweeper of
    /// N creatures prunes once).</summary>
    [Fact]
    public void ASweepOfManyCreatures_PrunesTheEndedEffectsOnce()
    {
        var bears = Bears(20);
        var before = _game.Services.Effects.PruneCount;

        _game.Services.Zones.MoveCardsTo(bears.Select(b => new ZoneMove(b, ZoneType.Graveyard)).ToList());

        (_game.Services.Effects.PruneCount - before).Should().Be(1);
    }

    /// <summary>One by one, each departure prunes.</summary>
    [Fact]
    public void CreaturesMovedOneByOne_PruneOnceEach()
    {
        var bears = Bears(3);
        var before = _game.Services.Effects.PruneCount;

        foreach (var bear in bears) _game.Services.Zones.MoveCardTo(bear, ZoneType.Graveyard);

        (_game.Services.Effects.PruneCount - before).Should().Be(3);
    }
}
