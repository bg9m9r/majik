using FluentAssertions;
using Majik.Bot.Search;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Xunit;
using Majik.TestSupport;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// Round-trip guard for SimState copy helpers — the fetchland copy-ctor bug
/// class: a copy helper that silently drops a field is invisible until a
/// live game hits the dropped path. Every copy helper must preserve
/// <see cref="SimState.AttackersDeclared"/>.
/// </summary>
public class SimStateRoundTripTests
{
    [Fact]
    public void CopyHelpers_PreserveAttackersDeclared()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var players = new[] { alice, bob };

        var root = SimState.Capture(
            players, alice, 5, PhaseStateType.Combat, bob,
            attackersDeclared: true);

        root.AttackersDeclared.Should().BeTrue();
        root.WithDeterminization(new[] { "Forest" }, 42)
            .AttackersDeclared.Should().BeTrue();
        root.WithDeterminization(new[] { "Forest" }, observedPublic: new[] { "Plains" }, 42)
            .AttackersDeclared.Should().BeTrue();
        root.WithDeterminization(new[] { "Forest" }, 42).WithWorldSeed(7)
            .AttackersDeclared.Should().BeTrue();
    }

    [Fact]
    public void Capture_DefaultsAttackersDeclared_ToFalse()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;

        var root = SimState.Capture(
            new[] { alice, bob }, alice, 5, PhaseStateType.Combat, bob);

        root.AttackersDeclared.Should().BeFalse();
    }
}
