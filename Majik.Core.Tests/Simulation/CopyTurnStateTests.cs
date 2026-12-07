using FluentAssertions;
using Majik.Core.Game;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #4729 — a simulated copy keeps one turn tally: the live game's, copied into
/// the copy's own <see cref="GameServices.TurnState"/>, which its driver and
/// its cards' remapped behaviour read.
/// </summary>
public sealed class CopyTurnStateTests
{
    [Fact]
    public void Copy_WithLiveTally_HoldsItInItsOwnTurnStateService()
    {
        using var game = new TestGame();
        game.Services.TurnState.RecordCreatureDied(game.Bob);

        var (copy, state) = GameBuilder.BuildCopy(game.Players, liveTurnState: game.Services.TurnState);

        state.TurnState.Should().BeSameAs(copy.Services.TurnState);
        copy.Services.TurnState.Should().NotBeSameAs(game.Services.TurnState);
        copy.Services.TurnState.CreaturesDiedThisTurn.Should().Be(1);
    }

    [Fact]
    public void Copy_WithoutLiveTally_StillHasATurnStateService()
    {
        using var game = new TestGame();

        var (copy, state) = GameBuilder.BuildCopy(game.Players);

        state.TurnState.Should().BeNull();
        copy.Services.TurnState.Should().NotBeNull();
        copy.Services.TurnState.Should().NotBeSameAs(game.Services.TurnState);
    }
}
