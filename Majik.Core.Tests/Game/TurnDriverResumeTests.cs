using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// Tests for <see cref="TurnDriver.RunTurnFromPhaseAsync"/> — the sim-only
/// resume entry point that skips beginning-phase init and any earlier phases,
/// then runs to end of turn exactly as RunTurnAsync would from that phase onward.
/// Used by the MCTS bot search to re-enter a cloned mid-game position.
/// </summary>
public class TurnDriverResumeTests
{
    private readonly TestGame _game = new();
    private IEventBus _bus => _game.Services.EventBus;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private TurnDriver NewDriver()
    {
        return new TurnDriver(
            players: _game.Players,
            agents: new Dictionary<Player, IPlayerAgent>
            {
                [_alice] = new DeterministicBotAgent(),
                [_bob] = new DeterministicBotAgent(),
            },
            stack: _game.Services.Stack,
            zoneService: _game.Services.Zones,
            triggerManager: _game.Services.Triggers,
            stackResolver: _game.Services.Resolver,
            stateBasedActions: _game.Services.StateBasedActions,
            priorityManager: _game.Services.Priority,
            combatFlow: _game.Services.Combat,
            continuousEffects: _game.Services.Effects,
            landDropTracker: _game.Services.LandDrops,
            eventBus: _bus);
    }

    private void SeedLibrary(Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            _game.Place(p, "Mountain", ZoneType.Library);
        }
    }

    /// <summary>
    /// Resuming at PostCombatMain must skip the combat phase entirely
    /// (no DeclareAttackers step) but still run to end of turn (Cleanup).
    /// </summary>
    [Fact]
    public async Task RunTurnFromPhase_PostCombatMain_SkipsCombat_RunsToEndOfTurn()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);
        var phases = new List<StepStateType>();
        _bus.Subscribe<StepStartedEvent>(e => phases.Add(e.StepType));

        var driver = NewDriver();
        await driver.RunTurnFromPhaseAsync(_alice, turnNumber: 3, resumePhase: PhaseStateType.PostCombatMain);

        phases.Should().NotContain(StepStateType.DeclareAttackers,
            "combat was skipped because we resumed at PostCombatMain");
        phases.Should().NotContain(StepStateType.BeginningOfCombat,
            "combat was skipped because we resumed at PostCombatMain");
        phases.Should().Contain(StepStateType.PostCombatMain,
            "post-combat main phase must run");
        phases.Should().Contain(StepStateType.End,
            "end step must run");
        phases.Should().Contain(StepStateType.Cleanup,
            "cleanup step must run — turn ran to completion");
    }

    /// <summary>
    /// Resuming at PreCombatMain must skip beginning-phase steps (Untap/Upkeep/Draw)
    /// but run all remaining phases: PreCombatMain, Combat, PostCombatMain, End, Cleanup.
    /// </summary>
    [Fact]
    public async Task RunTurnFromPhase_PreCombatMain_SkipsBeginning_RunsFromPreCombatMain()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);
        var phases = new List<StepStateType>();
        _bus.Subscribe<StepStartedEvent>(e => phases.Add(e.StepType));

        var driver = NewDriver();
        await driver.RunTurnFromPhaseAsync(_alice, turnNumber: 3, resumePhase: PhaseStateType.PreCombatMain);

        phases.Should().NotContain(StepStateType.Untap,
            "beginning phase is skipped on resume");
        phases.Should().NotContain(StepStateType.Upkeep,
            "beginning phase is skipped on resume");
        phases.Should().NotContain(StepStateType.Draw,
            "beginning phase is skipped on resume");
        phases.Should().Contain(StepStateType.PreCombatMain,
            "pre-combat main must run");
        phases.Should().Contain(StepStateType.Cleanup,
            "cleanup step must run — turn ran to completion");
    }

    /// <summary>
    /// Resuming at Combat must skip beginning phase and PreCombatMain,
    /// but still run Combat through to end of turn.
    /// </summary>
    [Fact]
    public async Task RunTurnFromPhase_Combat_SkipsPreCombatMain_RunsCombatOnward()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);
        var phases = new List<StepStateType>();
        _bus.Subscribe<StepStartedEvent>(e => phases.Add(e.StepType));

        var driver = NewDriver();
        await driver.RunTurnFromPhaseAsync(_alice, turnNumber: 3, resumePhase: PhaseStateType.Combat);

        phases.Should().NotContain(StepStateType.PreCombatMain,
            "pre-combat main was skipped");
        phases.Should().Contain(StepStateType.BeginningOfCombat,
            "combat phase must run");
        phases.Should().Contain(StepStateType.PostCombatMain,
            "post-combat main must run after combat");
        phases.Should().Contain(StepStateType.Cleanup,
            "cleanup step must run — turn ran to completion");
    }

    /// <summary>
    /// Resuming at TurnEnding (End step) must skip everything up to the end phase.
    /// </summary>
    [Fact]
    public async Task RunTurnFromPhase_TurnEnding_SkipsEverythingElse_RunsEndAndCleanup()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);
        var phases = new List<StepStateType>();
        _bus.Subscribe<StepStartedEvent>(e => phases.Add(e.StepType));

        var driver = NewDriver();
        await driver.RunTurnFromPhaseAsync(_alice, turnNumber: 3, resumePhase: PhaseStateType.TurnEnding);

        phases.Should().NotContain(StepStateType.PreCombatMain,
            "pre-combat main was skipped");
        phases.Should().NotContain(StepStateType.BeginningOfCombat,
            "combat was skipped");
        phases.Should().NotContain(StepStateType.PostCombatMain,
            "post-combat main was skipped");
        phases.Should().Contain(StepStateType.End,
            "end step must run");
        phases.Should().Contain(StepStateType.Cleanup,
            "cleanup step must run");
    }

    /// <summary>
    /// Resume does NOT call untap/draw — an existing tapped permanent must
    /// stay tapped (no untap step ran) and library size unchanged (no draw).
    /// </summary>
    [Fact]
    public async Task RunTurnFromPhase_DoesNotUntapOrDraw()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        // Put a tapped land on the battlefield.
        var mountain = (Permanent)_game.Place(_alice, "Mountain");
        mountain.Tap();
        mountain.IsTapped.Should().BeTrue("precondition");

        var libraryBefore = _alice.Zones.Library.Count;

        var driver = NewDriver();
        await driver.RunTurnFromPhaseAsync(_alice, turnNumber: 3, resumePhase: PhaseStateType.PostCombatMain);

        mountain.IsTapped.Should().BeTrue("untap step did not run — permanent remains tapped");
        // Cleanup discards to hand size, but library should be untouched (no draw step).
        _alice.Zones.Library.Count.Should().Be(libraryBefore, "draw step did not run");
    }

    /// <summary>
    /// Resuming at TurnBeginning maps to PreCombatMain (beginning phase is always skipped on resume).
    /// Runs from PreCombatMain to end of turn.
    /// </summary>
    [Fact]
    public async Task RunTurnFromPhase_TurnBeginning_MapsToPreCombatMain()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);
        var phases = new List<StepStateType>();
        _bus.Subscribe<StepStartedEvent>(e => phases.Add(e.StepType));

        var driver = NewDriver();
        // TurnBeginning is the beginning phase — on resume it maps to PreCombatMain
        // since the beginning phase init is always skipped.
        await driver.RunTurnFromPhaseAsync(_alice, turnNumber: 3, resumePhase: PhaseStateType.TurnBeginning);

        phases.Should().NotContain(StepStateType.Untap, "beginning phase is always skipped on resume");
        phases.Should().Contain(StepStateType.PreCombatMain, "maps to PreCombatMain");
        phases.Should().Contain(StepStateType.Cleanup, "ran to end of turn");
    }
}
