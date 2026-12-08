using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

/// <summary>
/// CR 305.2 — a player may play at most one land per turn (unless an
/// extra-land effect bumps the cap). Regression for a bug where a
/// <see cref="HeuristicBotAgent"/> driven through <see cref="TurnDriver"/>
/// played multiple lands in one main phase because the
/// <see cref="PriorityLoop"/> the driver constructed each priority round
/// was not given the turn's <see cref="LandDropTracker"/>. Without that
/// wiring, <c>PriorityLoop.ApplyActionAsync</c>'s <c>PlayLand</c> branch
/// skipped both the <c>CanPlayLand</c> gate and the
/// <c>RecordLandPlayed</c> counter increment — every <c>PriorityAction.PlayLand</c>
/// the bot proposed simply succeeded.
/// </summary>
public class TurnDriverBotLandDropTests
{
    [Fact]
    public async Task HeuristicBot_WithMultipleLandsInHand_PlaysAtMostOnePerTurn()
    {
        var game = new TestGame();
        var bus = game.Services.EventBus;
        var alice = game.Alice;
        var bob = game.Bob;
        var players = game.Players;
        var tracker = game.Services.LandDrops;

        // Two basic lands in Alice's hand — bot will iterate over them.
        game.Place(alice, "Mountain", ZoneType.Hand);
        game.Place(alice, "Mountain", ZoneType.Hand);

        // Minimal libraries so the draw step + cleanup don't crash.
        foreach (var p in players)
        {
            for (var i = 0; i < 5; i++)
            {
                game.Place(p, "Mountain", ZoneType.Library);
            }
        }

        game.SetAgent(alice, new HeuristicBotAgent());
        game.SetAgent(bob, new DeterministicBotAgent());

        await game.RunTurnAsync(alice, turn: 2);

        // CR 305.2 — only one of the two lands should have actually
        // entered the battlefield. The other stays in hand.
        var landsOnField = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasType(Majik.Core.Cards.Types.CardType.Land));
        landsOnField.Should().Be(1, "CR 305.2 caps a player at one land drop per turn");
        tracker.DropsUsedThisTurn(alice).Should().Be(1);
    }

    [Fact]
    public async Task HeuristicBot_LandCap_ResetsOnNextTurn()
    {
        var game = new TestGame();
        var bus = game.Services.EventBus;
        var alice = game.Alice;
        var bob = game.Bob;
        var players = game.Players;
        var tracker = game.Services.LandDrops;

        // Two lands in hand → bot plays one per turn over two turns.
        game.Place(alice, "Mountain", ZoneType.Hand);
        game.Place(alice, "Mountain", ZoneType.Hand);

        foreach (var p in players)
        {
            for (var i = 0; i < 5; i++)
            {
                game.Place(p, "Mountain", ZoneType.Library);
            }
        }

        game.SetAgent(alice, new HeuristicBotAgent());
        game.SetAgent(bob, new DeterministicBotAgent());

        await game.RunTurnAsync(alice, turn: 2);
        var afterTurn1 = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasType(Majik.Core.Cards.Types.CardType.Land));
        tracker.DropsUsedThisTurn(alice).Should().Be(1);

        await game.RunTurnAsync(alice, turn: 3);
        var afterTurn2 = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasType(Majik.Core.Cards.Types.CardType.Land));

        // CR 305.2 — second turn the cap resets so the second land lands.
        afterTurn1.Should().Be(1);
        afterTurn2.Should().Be(2);
    }

    /// <summary>
    /// CR 305.2 modified by extra-land effects (Azusa, Lost but Seeking;
    /// Exploration): bumping <see cref="LandDropTracker.SetMaxLandDropsThisTurn"/>
    /// must let the bot play more lands in that turn. Guards against the
    /// fix over-correcting by hard-capping at one.
    /// </summary>
    [Fact]
    public async Task HeuristicBot_WithExtraLandDropsThisTurn_PlaysUpToCap()
    {
        var game = new TestGame();
        var bus = game.Services.EventBus;
        var alice = game.Alice;
        var bob = game.Bob;
        var players = game.Players;
        var tracker = game.Services.LandDrops;

        for (var l = 0; l < 3; l++)
        {
            game.Place(alice, "Mountain", ZoneType.Hand);
        }

        foreach (var p in players)
        {
            for (var i = 0; i < 5; i++)
            {
                game.Place(p, "Mountain", ZoneType.Library);
            }
        }

        // Azusa-style effect: bump the per-turn cap each turn. TurnDriver
        // publishes TurnStartedEvent BEFORE calling LandDropTracker.ResetTurn,
        // so subscribing to that event would have the reset clobber the bump.
        // Subscribing to the first StepStartedEvent (Untap) fires after the
        // reset, which mirrors how a real continuous static ability would
        // re-apply its effect after turn-state mutation.
        bus.Subscribe<StepStartedEvent>(e =>
        {
            if (ReferenceEquals(e.Player, alice)
                && e.StepType == Majik.Core.StateMachine.StepStateType.Untap)
            {
                tracker.SetMaxLandDropsThisTurn(alice, 3);
            }
        });

        game.SetAgent(alice, new HeuristicBotAgent());
        game.SetAgent(bob, new DeterministicBotAgent());

        await game.RunTurnAsync(alice, turn: 2);

        var landsOnField = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasType(Majik.Core.Cards.Types.CardType.Land));
        landsOnField.Should().Be(3, "Azusa-style cap=3 should let the bot drop all three lands");
        tracker.DropsUsedThisTurn(alice).Should().Be(3);
    }
}
