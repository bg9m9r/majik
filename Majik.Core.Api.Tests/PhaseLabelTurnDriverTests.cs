using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// End-to-end (engine → wire) regression guarding that the two main phases
/// serialize to distinct labels, so the portal's phase indicator can tell
/// pre-combat from post-combat main.
///
/// Drives a real turn through the production <see cref="TurnDriver"/> (run by
/// the game's own <see cref="Majik.Core.Game.GameDriver"/>) and replays the captured <see cref="StepStartedEvent"/> phase
/// labels. Since Slice 3 each main phase carries its own first-class
/// <see cref="StepStateType"/> value (PreCombatMain / PostCombatMain), so
/// the label is authoritative without consulting the turn state.
///
/// CR 505 — the two main phases are distinct steps; clients key on the
/// "PreCombatMain" / "PostCombatMain" wire labels.
/// </summary>
public class PhaseLabelTurnDriverTests
{
    [Fact]
    public async Task TurnDriver_EmitsDistinctPreAndPostCombatMainWireLabels()
    {
        var library = Enumerable.Repeat("Mountain", 5).ToArray();
        var game = new TestGame(alice: new(Deck: library), bob: new(Deck: library));
        var alice = game.Alice;
        game.SetAgent(game.Alice, new DeterministicBotAgent());
        game.SetAgent(game.Bob, new DeterministicBotAgent());
        var bus = game.Services.EventBus;

        // Mirror GameFacade's wire-serialization path: since Slice 3 the
        // phase value itself carries the pre/post distinction, so each main
        // StepStartedEvent's label comes straight from its phase. We still
        // track the turn-state (as GameFacade does) but it no longer affects
        // the label. Record the order the two main steps serialize.
        PhaseStateType? currentTurnState = null;
        var mainLabels = new List<string>();
        bus.Subscribe<PhaseStateChangedEvent>(e => currentTurnState = e.CurrentState);
        bus.Subscribe<StepStartedEvent>(e =>
        {
            if (!e.StepType.IsMain()) return;
            mainLabels.Add(PhaseLabelResolver.Resolve(e.StepType, currentTurnState));
        });

        await game.RunTurnAsync(alice, turn: 2);

        // A normal turn has exactly two main phases (CR 505.1).
        mainLabels.Should().HaveCount(2);
        mainLabels[0].Should().Be(PhaseLabelResolver.PreCombatMain);
        mainLabels[1].Should().Be(PhaseLabelResolver.PostCombatMain);
    }
}
