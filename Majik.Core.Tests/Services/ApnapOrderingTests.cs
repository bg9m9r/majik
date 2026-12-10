using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Events;
using Moq;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Services;

/// <summary>
/// CR 101.4, 603.3b — <see cref="ApnapOrdering"/>, the one place players and
/// their triggers are put in APNAP order, at two seats and at four.
/// </summary>
public class ApnapOrderingTests : IDisposable
{
    private readonly TestGame _game = new(carol: new(), dave: new());
    private Player Alice => _game.Players[0];
    private Player Bob => _game.Players[1];
    private Player Carol => _game.Players[2];
    private Player Dave => _game.Players[3];

    public void Dispose() => _game.Dispose();

    [Fact]
    public void Players_StartWithTheActivePlayer_ThenFollowTurnOrder()
    {
        // CR 101.4 — "the active player … then the next player in turn order".
        ApnapOrdering.Players(_game.Players, Carol).Should().Equal(Carol, Dave, Alice, Bob);
        ApnapOrdering.Players(_game.Players, Alice).Should().Equal(Alice, Bob, Carol, Dave);
        ApnapOrdering.Players(_game.Players, Dave).Should().Equal(Dave, Alice, Bob, Carol);
    }

    [Fact]
    public void Players_WithNoActivePlayer_AreInTurnOrder()
    {
        ApnapOrdering.Players(_game.Players, activePlayer: null).Should().Equal(Alice, Bob, Carol, Dave);
    }

    [Fact]
    public void Players_OfAGame_LeaveOutAPlayerWhoHasLeft()
    {
        // CR 800.4a — a player who has left the game chooses nothing.
        _game.SetTurn(Carol);
        Dave.MarkLost();

        ApnapOrdering.Players(_game.Context(Alice)).Should().Equal(Carol, Alice, Bob);
    }

    [Fact]
    public void Opponents_AreInApnapOrder_WhoeverAsks()
    {
        // CR 102.2, 101.4 — Bob's opponents on Carol's turn: Carol first.
        _game.SetTurn(Carol);

        ApnapOrdering.Opponents(_game.Context(Bob), Bob).Should().Equal(Carol, Dave, Alice);
        ApnapOrdering.Opponents(_game.Context(Carol), Carol).Should().Equal(Dave, Alice, Bob);
        _game.Context(Bob).Opponents.Should().Equal(Carol, Dave, Alice);
    }

    [Fact]
    public void By_OrdersWhatBelongsToPlayers_KeepingEachPlayersOwnOrder()
    {
        var items = new[] { (Bob, "b1"), (Alice, "a1"), (Dave, "d1"), (Bob, "b2"), (Carol, "c1") };

        ApnapOrdering.By(items, static i => i.Item1, _game.Players, Carol)
            .Select(static i => i.Item2)
            .Should().Equal("c1", "d1", "a1", "b1", "b2");
    }

    [Fact]
    public void By_PutsWhatBelongsToNobodyLast()
    {
        var items = new (Player?, string)[] { (null, "x"), (Bob, "b"), (Alice, "a") };

        ApnapOrdering.By(items, static i => i.Item1, _game.Players, Bob)
            .Select(static i => i.Item2)
            .Should().Equal("b", "a", "x");
    }

    [Fact]
    public void Triggers_ActivePlayersFirst_ThenEachOtherPlayerInTurnOrder()
    {
        // CR 603.3b — four players, each with one trigger, on Carol's turn.
        var a = TrigFor(Alice, timestamp: 10);
        var b = TrigFor(Bob, timestamp: 20);
        var c = TrigFor(Carol, timestamp: 30);
        var d = TrigFor(Dave, timestamp: 40);

        var groups = ApnapOrdering.Triggers(new[] { a, b, c, d }, _game.Players, Carol);

        groups.Select(static g => g.Controller).Should().Equal(Carol, Dave, Alice, Bob);
        groups.SelectMany(static g => g.Abilities).Should().Equal(c, d, a, b);
    }

    [Fact]
    public void Triggers_OfOnePlayer_AreInTheOrderTheyTriggered_AndByTimestampWhenNobodyOrdersThem()
    {
        var first = TrigFor(Alice, timestamp: 10);
        var second = TrigFor(Alice, timestamp: 20);
        var third = TrigFor(Alice, timestamp: 30);

        var group = ApnapOrdering.Triggers(new[] { third, first, second }, _game.Players, Alice)
            .Should().ContainSingle().Subject;

        // What their controller is shown, to order (CR 603.3b) …
        group.Abilities.Should().Equal(third, first, second);
        // … and how they go on the stack when nobody answers for the player.
        group.InTimestampOrder().Should().Equal(first, second, third);
    }

    [Fact]
    public void Triggers_MixedPlayers_GroupPerPlayerInApnapOrder()
    {
        var aliceA = TrigFor(Alice, timestamp: 5);
        var aliceB = TrigFor(Alice, timestamp: 15);
        var bobA = TrigFor(Bob, timestamp: 10);
        var bobB = TrigFor(Bob, timestamp: 20);

        var groups = ApnapOrdering.Triggers(new[] { bobB, aliceB, bobA, aliceA }, _game.Players, Alice);

        groups.SelectMany(static g => g.InTimestampOrder()).Should().Equal(aliceA, aliceB, bobA, bobB);
    }

    [Fact]
    public void Triggers_ThatTriggeredOnAnotherTriggering_GoOnInASecondApnapPass()
    {
        // CR 603.3b — "Then, each player in APNAP order puts all remaining
        // triggered abilities they control on the stack": the active player's
        // ability that triggered on another's triggering goes on after every
        // player's ordinary triggers, so it resolves before them.
        var aliceOrdinary = TrigFor(Alice, timestamp: 10);
        var aliceOnTrigger = TrigFor(Alice, timestamp: 20, onAnotherTriggering: true);
        var bobOrdinary = TrigFor(Bob, timestamp: 30);
        var daveOnTrigger = TrigFor(Dave, timestamp: 5, onAnotherTriggering: true);
        var daveOrdinary = TrigFor(Dave, timestamp: 40);

        var groups = ApnapOrdering.Triggers(
            new[] { daveOnTrigger, aliceOnTrigger, bobOrdinary, daveOrdinary, aliceOrdinary }, _game.Players, Alice);

        groups.SelectMany(static g => g.Abilities)
            .Should().Equal(aliceOrdinary, bobOrdinary, daveOrdinary, aliceOnTrigger, daveOnTrigger);
        groups.Select(static g => g.Controller).Should().Equal(Alice, Bob, Dave, Alice, Dave);
    }

    [Fact]
    public void Triggers_OfNothing_AreNoGroups()
    {
        ApnapOrdering.Triggers(Array.Empty<ITriggeredAbility>(), _game.Players, Alice).Should().BeEmpty();
    }

    private static ITriggeredAbility TrigFor(Player controller, long timestamp, bool onAnotherTriggering = false)
    {
        var mock = new Mock<ITriggeredAbility>();
        mock.SetupGet(a => a.Controller).Returns(controller);
        mock.SetupGet(a => a.Timestamp).Returns(new DateTime(2026, 1, 1).AddTicks(timestamp));
        mock.SetupGet(a => a.Condition).Returns(onAnotherTriggering
            ? new AbilityTriggeredCondition(static (_, _) => true)
            : new EventTriggerCondition<StepStartedEvent>(static (_, _) => false));
        return mock.Object;
    }
}
