using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.StateMachine;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4509 — what a game registers while its cards are built is in force during
/// the run. Before the game owned its stores it went to the process-wide
/// fallback and did nothing in play.
/// </summary>
public class RegisteredBeforeTheRunInAGameTests
{
    /// <summary>Who drew in a draw step, by turn.</summary>
    private static List<(int Turn, string Player)> DrawStepDraws(LiveTable t)
    {
        var draws = new List<(int, string)>();
        var turn = 0;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => turn = e.TurnNumber);
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e =>
        {
            if (t.Facade.CurrentPhase == StepStateType.Draw) draws.Add((turn, e.Player.Name));
        });
        return draws;
    }

    /// <summary>CR 614.10 — "Skip your draw step", registered as the card is built.</summary>
    [Fact]
    public async Task Necrodominance_ItsControllerSkipsTheDrawStep()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Necrodominance"]), new Seat());
        t.XAnswer = 0; // the end-step "pay any amount of life" draws nothing
        var draws = DrawStepDraws(t);

        await t.RunAsync(_ => null, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        draws.Should().Equal((2, "Bob"));
    }

    /// <summary>CR 614.10 — the same "Skip your draw step" on Solitary
    /// Confinement. Alice keeps it at her upkeep by discarding (the "may" is
    /// answered yes), so it is on the battlefield at her draw step.</summary>
    [Fact]
    public async Task SolitaryConfinement_ItsControllerSkipsTheDrawStep()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears", "Grizzly Bears"], Battlefield: ["Solitary Confinement"]), new Seat());
        var draws = DrawStepDraws(t);

        await t.RunAsync(_ => null, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        t.In(t.Alice, Majik.Core.Zones.ZoneType.Battlefield, "Solitary Confinement").Should().NotBeNull();
        draws.Should().Equal((2, "Bob"));
    }

    [Fact]
    public async Task Necrodominance_InHand_NobodySkips()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Necrodominance"]), new Seat());
        var draws = DrawStepDraws(t);

        await t.RunAsync(_ => null, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        draws.Should().Equal((2, "Bob"), (3, "Alice"));
    }
}
