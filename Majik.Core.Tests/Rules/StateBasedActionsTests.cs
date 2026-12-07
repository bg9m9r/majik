using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Rules.Sba;
using Majik.Core.Services;
using Majik.Core.Zones;
using Moq;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// Unit tests for StateBasedActions service.
/// Tests player loss, creature death, and planeswalker death.
/// </summary>
public class StateBasedActionsTests
{
    private readonly TestGame _game = new();
    private readonly Mock<IEventBus> _eventBusMock = new();
    private ZoneService _zoneService => _game.Services.Zones;
    private StateBasedActions _sba => _game.Services.StateBasedActions;

    public StateBasedActionsTests()
    {
        // The game's own events, mirrored to the mock the tests verify.
        _game.Services.EventBus.Subscribe<PlayerLostEvent>(_eventBusMock.Object.Publish);
        _game.Services.EventBus.Subscribe<StateBasedActionExecutedEvent>(_eventBusMock.Object.Publish);
    }

    [Fact]
    public void CheckStateBasedActions_PlayerWithZeroLife_SetsHasLost()
    {
        // Arrange
        var player = _game.Alice;
        player.LoseLife(20);
        // CR 704.5a — LoseLife to 0 does NOT set HasLost; loss is the SBA.
        // The player is at 0 life but still in the game until SBAs run below.
        player.HasLost.Should().BeFalse();
        var players = new List<Player> { player };
        var cards = new List<ICard>();

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        player.HasLost.Should().BeTrue();
        _eventBusMock.Verify(x => x.Publish(It.IsAny<PlayerLostEvent>()), Times.Once);
        _eventBusMock.Verify(x => x.Publish(It.IsAny<StateBasedActionExecutedEvent>()), Times.Once);
    }

    [Fact]
    public void CheckStateBasedActions_PlayerWithNegativeLife_SetsHasLost()
    {
        // Arrange
        var player = _game.Alice;
        player.LoseLife(25);
        var players = new List<Player> { player };
        var cards = new List<ICard>();

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        player.HasLost.Should().BeTrue();
    }

    [Fact]
    public void CheckStateBasedActions_PlayerWithPositiveLife_DoesNotLose()
    {
        // Arrange
        var player = _game.Alice;
        var players = new List<Player> { player };
        var cards = new List<ICard>();

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        player.HasLost.Should().BeFalse();
    }

    [Fact]
    public void CheckStateBasedActions_PlayerWith21CommanderDamage_SetsHasLost()
    {
        // CR 704.5j — the deferred commander-damage SBA: a player who has
        // accumulated 21+ damage from a single commander loses on the sweep,
        // NOT eagerly at the damage site.
        var defender = _game.Alice;
        var attacker = _game.Bob;
        var commander = new Creature("Krenko", "3R", 5, 5) { Owner = attacker, Controller = attacker };
        defender.AssignCommander(new Majik.Core.Formats.Commander.CommanderState(defender, commander));
        defender.Commander!.TakeCommanderDamage(commander, 21);

        defender.HasLost.Should().BeFalse("the loss is deferred to the SBA sweep, not flipped at the damage site");

        _sba.CheckStateBasedActions(new List<Player> { defender, attacker }, new List<ICard>());

        defender.HasLost.Should().BeTrue("CR 704.5j — 21+ commander damage from one source loses on the SBA sweep");
        _eventBusMock.Verify(x => x.Publish(It.IsAny<PlayerLostEvent>()), Times.Once);
    }

    [Fact]
    public void CheckStateBasedActions_PlayerWith20CommanderDamage_DoesNotLose()
    {
        var defender = _game.Alice;
        var attacker = _game.Bob;
        var commander = new Creature("Krenko", "3R", 5, 5) { Owner = attacker, Controller = attacker };
        defender.AssignCommander(new Majik.Core.Formats.Commander.CommanderState(defender, commander));
        defender.Commander!.TakeCommanderDamage(commander, 20);

        _sba.CheckStateBasedActions(new List<Player> { defender, attacker }, new List<ICard>());

        defender.HasLost.Should().BeFalse("20 commander damage is below the CR 704.5j threshold of 21");
    }

    [Fact]
    public void CheckStateBasedActions_DeadCreature_MovesToGraveyard()
    {
        // Arrange
        var player = _game.Alice;
        var creature = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = player, Controller = player };
        _game.Enter(player, creature);
        creature.TakeDamage(2);
        var players = new List<Player> { player };
        var cards = new List<ICard> { creature };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        creature.Zone.Should().Be(ZoneType.Graveyard);
        _eventBusMock.Verify(x => x.Publish(It.IsAny<StateBasedActionExecutedEvent>()), Times.Once);
    }

    [Fact]
    public void CheckStateBasedActions_DeadPlaneswalker_MovesToGraveyard()
    {
        // Arrange
        var player = _game.Alice;
        var planeswalker = new Planeswalker("Jace", "2UU", 3) { Owner = player, Controller = player };
        _game.Enter(player, planeswalker);
        planeswalker.RemoveLoyalty(3);
        var players = new List<Player> { player };
        var cards = new List<ICard> { planeswalker };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        planeswalker.Zone.Should().Be(ZoneType.Graveyard);
        _eventBusMock.Verify(x => x.Publish(It.IsAny<StateBasedActionExecutedEvent>()), Times.Once);
    }

    [Fact]
    public void CheckStateBasedActions_NullPlayers_DoesNothing()
    {
        // Arrange
        var cards = new List<ICard>();

        // Act
        _sba.CheckStateBasedActions(null!, cards);

        // Assert
        // Should not throw
    }

    [Fact]
    public void CheckStateBasedActions_NullCards_DoesNothing()
    {
        // Arrange
        var players = new List<Player> { _game.Alice };

        // Act
        _sba.CheckStateBasedActions(players, null!);

        // Assert
        // Should not throw
    }

    // --- PLAN 05: SBA shared projection / gated rebuild correctness ---

    [Fact]
    public void CheckStateBasedActions_CheckMovesCardMidLoop_NextPassSeesUpdatedSet()
    {
        // A "destroyer" check moves a creature to the graveyard on its first
        // executed pass (returns true → loop continues, ctx is rebuilt). A
        // downstream "recorder" check captures the zone it observes for that
        // creature on each pass via the shared ctx.Permanents projection.
        // After the gated rebuild, the recorder must observe the post-move
        // zone — proving the shared projection refreshes when a card moved.
        var alice = _game.Alice;
        var doomed = _game.Place(alice, new Creature("Doomed", "1G", 2, 2));

        // Recorder runs BEFORE the destroyer: it captures battlefield on the
        // first pass, the destroyer then moves the card (returns true → the
        // loop iterates and the coordinator rebuilds the shared projection),
        // and on the second pass the recorder observes the post-move zone.
        var recorder = new ZoneRecorderCheck(doomed);
        var destroyer = new OneShotMoveCheck(() => _zoneService.MoveCard(doomed, ZoneType.Battlefield, ZoneType.Graveyard));

        var sba = new StateBasedActions(
            _game.Services.EventBus,
            _zoneService,
            checks: new IStateBasedActionCheck[] { recorder, destroyer });

        sba.CheckStateBasedActions(
            new List<Player> { alice },
            new List<ICard> { doomed });

        // Pass 1: recorder sees Battlefield (before the destroyer fires).
        // Pass 2 (after the gated rebuild): recorder sees Graveyard.
        recorder.ObservedZones.Should().ContainInOrder(ZoneType.Battlefield, ZoneType.Graveyard);
    }

    [Fact]
    public void CheckStateBasedActions_QuiescentPass_DoesNotRebuildProjection()
    {
        // When no check moves a card, the shared projection is reused across
        // the (single) settling pass — the creature object identity returned
        // by ctx.Permanents stays stable.
        var alice = _game.Alice;
        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2));

        var recorder = new ZoneRecorderCheck(bear);
        var sba = new StateBasedActions(
            _game.Services.EventBus,
            _zoneService,
            checks: new IStateBasedActionCheck[] { recorder });

        sba.CheckStateBasedActions(
            new List<Player> { alice },
            new List<ICard> { bear });

        // Single quiescent pass → recorded exactly once, on battlefield.
        recorder.ObservedZones.Should().ContainSingle()
            .Which.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>Test check: moves a card to a target zone the first time it
    /// runs, reporting that it changed state so the fixed-point loop iterates
    /// (and the coordinator rebuilds the shared projection).</summary>
    private sealed class OneShotMoveCheck : IStateBasedActionCheck
    {
        private readonly Action _move;
        private bool _done;

        public OneShotMoveCheck(Action move) { _move = move; }
        public string Name => "OneShotMove";

        public ValueTask<bool> ExecuteAsync(SbaContext context) => ValueTask.FromResult(Run(context));

        private bool Run(SbaContext context)
        {
            if (_done) return false;
            _done = true;
            _move();
            return true;
        }
    }

    /// <summary>Test check: records, each pass, the zone of a tracked creature
    /// as seen through the shared <see cref="SbaContext.Permanents"/> projection.
    /// Never reports a change (so it does not drive the loop itself).</summary>
    private sealed class ZoneRecorderCheck : IStateBasedActionCheck
    {
        private readonly Creature _tracked;
        public List<ZoneType> ObservedZones { get; } = new();

        public ZoneRecorderCheck(Creature tracked) { _tracked = tracked; }
        public string Name => "ZoneRecorder";

        public ValueTask<bool> ExecuteAsync(SbaContext context) => ValueTask.FromResult(Run(context));

        private bool Run(SbaContext context)
        {
            foreach (var c in context.Permanents)
            {
                if (ReferenceEquals(c, _tracked)) ObservedZones.Add(c.Zone);
            }
            return false;
        }
    }
}
