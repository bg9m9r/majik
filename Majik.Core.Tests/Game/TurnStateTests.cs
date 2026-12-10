using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

/// <summary>
/// Unit and integration tests for <see cref="TurnState"/> — per-turn counters
/// for revolt, connive X, and draw watchers.
/// </summary>
public class TurnStateTests
{
    private readonly TestGame _game = new();

    // -----------------------------------------------------------------------
    // Pure unit tests — TurnState in isolation
    // -----------------------------------------------------------------------

    [Fact]
    public void RecordCreatureDied_IncrementsGlobalAndPerControllerCounters()
    {
        var ts = new TurnState();
        var alice = _game.Alice;

        ts.RecordCreatureDied(alice);

        ts.CreaturesDiedThisTurn.Should().Be(1);
        ts.CreaturesDiedByController(alice).Should().Be(1);
    }

    [Fact]
    public void RecordPermanentLeftBattlefield_IncrementsGlobalAndPerControllerCounters()
    {
        var ts = new TurnState();
        var bob = _game.Bob;

        ts.RecordPermanentLeftBattlefield(bob);

        ts.PermanentsLeftBattlefieldThisTurn.Should().Be(1);
        ts.PermanentsLeftByController(bob).Should().Be(1);
    }

    [Fact]
    public void RecordAttackersDeclared_FeedsBothTurnAndCombatTallies()
    {
        var ts = new TurnState();

        ts.RecordAttackersDeclared(3);

        ts.AttackersDeclaredThisTurn.Should().Be(3);
        ts.AttackersDeclaredThisCombat.Should().Be(3);
    }

    [Fact]
    public void RecordAttackersDeclared_IgnoresZeroOrNegativeCounts()
    {
        var ts = new TurnState();

        ts.RecordAttackersDeclared(0);
        ts.RecordAttackersDeclared(-2);

        ts.AttackersDeclaredThisTurn.Should().Be(0);
        ts.AttackersDeclaredThisCombat.Should().Be(0);
    }

    [Fact]
    public void BeginCombat_ResetsPerCombatTally_ButNotTurnCumulative()
    {
        // CR 508.1 — "number of attacking creatures" effects (Raffine, Scheming
        // Seer) read the CURRENT combat's attacker count, not the turn sum. On
        // an extra-combat turn (Aggravated Assault etc.) the second combat must
        // not inherit the first combat's attacker count.
        var ts = new TurnState();

        // First combat: 2 attackers.
        ts.BeginCombat();
        ts.RecordAttackersDeclared(2);
        ts.AttackersDeclaredThisCombat.Should().Be(2);
        ts.AttackersDeclaredThisTurn.Should().Be(2);

        // Extra combat (CR 506.4): 1 attacker. Per-combat tally resets to this
        // combat's count; the turn-cumulative tally keeps summing.
        ts.BeginCombat();
        ts.AttackersDeclaredThisCombat.Should().Be(0, "per-combat tally resets at each combat begin");
        ts.RecordAttackersDeclared(1);

        ts.AttackersDeclaredThisCombat.Should().Be(1,
            "X = attackers in the CURRENT combat (CR 508.1), not the turn sum");
        ts.AttackersDeclaredThisTurn.Should().Be(3,
            "turn-cumulative tally still sums both combats");
    }

    [Fact]
    public void RevoltActive_FalseUntilAPermanentLeaves()
    {
        var ts = new TurnState();
        var alice = _game.Alice;

        ts.RevoltActive(alice).Should().BeFalse();

        ts.RecordPermanentLeftBattlefield(alice);

        ts.RevoltActive(alice).Should().BeTrue();
    }

    [Fact]
    public void RecordCardDrawn_IncrementsPerPlayerCount()
    {
        var ts = new TurnState();
        var alice = _game.Alice;
        var bob = _game.Bob;

        ts.RecordCardDrawn(alice);
        ts.RecordCardDrawn(alice);
        ts.RecordCardDrawn(bob);

        ts.CardsDrawnByPlayer(alice).Should().Be(2);
        ts.CardsDrawnByPlayer(bob).Should().Be(1);
    }

    [Fact]
    public void Reset_ClearsAllCounters()
    {
        var ts = new TurnState();
        var alice = _game.Alice;

        ts.RecordCreatureDied(alice);
        ts.RecordPermanentLeftBattlefield(alice);
        ts.RecordCardDrawn(alice);

        ts.Reset();

        ts.CreaturesDiedThisTurn.Should().Be(0);
        ts.PermanentsLeftBattlefieldThisTurn.Should().Be(0);
        ts.CreaturesDiedByController(alice).Should().Be(0);
        ts.PermanentsLeftByController(alice).Should().Be(0);
        ts.CardsDrawnByPlayer(alice).Should().Be(0);
        ts.RevoltActive(alice).Should().BeFalse();
    }

    [Fact]
    public void RecordCreatureDied_NullController_OnlyIncrementsGlobalCounter()
    {
        var ts = new TurnState();
        var alice = _game.Alice;

        ts.RecordCreatureDied(null);

        ts.CreaturesDiedThisTurn.Should().Be(1);
        ts.CreaturesDiedByController(alice).Should().Be(0);
    }

    [Fact]
    public void MultipleCreatureDeaths_AccumulateCorrectly()
    {
        var ts = new TurnState();
        var alice = _game.Alice;
        var bob = _game.Bob;

        ts.RecordCreatureDied(alice);
        ts.RecordCreatureDied(alice);
        ts.RecordCreatureDied(bob);

        ts.CreaturesDiedThisTurn.Should().Be(3);
        ts.CreaturesDiedByController(alice).Should().Be(2);
        ts.CreaturesDiedByController(bob).Should().Be(1);
    }

    // -----------------------------------------------------------------------
    // Integration tests — TurnDriver wires the counters
    // -----------------------------------------------------------------------

    /// <summary>The turn tally of the game's own driver.</summary>
    private sealed record LiveTurn(TurnState TurnState);

    /// <summary>The game with libraries to draw from.</summary>
    private (LiveTurn driver, Player alice, Player bob) SeedGame()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;

        // Seed minimal libraries so the turn can run through draw step.
        foreach (var p in _game.Players)
        {
            for (var i = 0; i < 5; i++)
            {
                _game.Place(p, "Mountain", ZoneType.Library);
            }
        }

        _game.SetAgent(alice, new DeterministicBotAgent());
        _game.SetAgent(bob, new DeterministicBotAgent());

        return (new LiveTurn(_game.Context(alice).TurnState!), alice, bob);
    }

    [Fact]
    public void CreatureDying_IncrementsTurnStateCount()
    {
        var (driver, alice, _) = SeedGame();

        // Place a bear on Alice's battlefield.
        var bear = _game.Place(alice, new Majik.Core.Cards.Creature("Bear", "1G", 2, 2));

        // The bear dies: the zone service announces battlefield → graveyard.
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);

        driver.TurnState.CreaturesDiedThisTurn.Should().Be(1);
        driver.TurnState.CreaturesDiedByController(alice).Should().Be(1);
        driver.TurnState.PermanentsLeftBattlefieldThisTurn.Should().Be(1);
        driver.TurnState.PermanentsLeftByController(alice).Should().Be(1);
    }

    [Fact]
    public void NonCreaturePermanentLeaving_DoesNotIncrementCreatureCounter()
    {
        var (driver, alice, _) = SeedGame();

        var artifact = _game.Place(alice, new Majik.Core.Cards.Artifact("Sword", "2"));

        _game.Services.Zones.MoveCard(artifact, ZoneType.Battlefield, ZoneType.Graveyard);

        driver.TurnState.CreaturesDiedThisTurn.Should().Be(0, "artifacts are not creatures");
        driver.TurnState.PermanentsLeftBattlefieldThisTurn.Should().Be(1);
        driver.TurnState.PermanentsLeftByController(alice).Should().Be(1);
    }

    [Fact]
    public async Task TurnState_ResetsAtTurnBegin()
    {
        var (driver, alice, bob) = SeedGame();

        // Simulate some events from a "previous turn".
        var bear = _game.Place(alice, new Majik.Core.Cards.Creature("Bear", "1G", 2, 2));
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);

        driver.TurnState.CreaturesDiedThisTurn.Should().Be(1);

        // Now start a fresh turn — TurnDriver.RunTurnAsync calls TurnState.Reset()
        // before processing any steps.
        await _game.RunTurnAsync(bob, turn: 2);

        driver.TurnState.CreaturesDiedThisTurn.Should().Be(0,
            "TurnState.Reset() is called at the start of each RunTurnAsync");
        driver.TurnState.PermanentsLeftBattlefieldThisTurn.Should().Be(0);
        driver.TurnState.RevoltActive(alice).Should().BeFalse();
    }

    [Fact]
    public void CardDrawn_IncrementsTurnStateDrawCounter()
    {
        var (driver, alice, _) = SeedGame();

        // Simulate a card-draw event.
        var card = new Majik.Core.Cards.Creature("Bear", "1G", 2, 2) { Owner = alice };
        _game.Services.EventBus.Publish(new CardDrawnEvent(card, alice));

        driver.TurnState.CardsDrawnByPlayer(alice).Should().Be(1);
    }
}
