using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Simulation;

public sealed class SandboxResumeTests
{
    /// <summary>
    /// Verifies that SandboxGame.ResumeAsync:
    ///   1. Does NOT reshuffle libraries (library order preserved on the ORIGINAL — sandboxing is on clones).
    ///   2. Does NOT mutate the original player objects (life, library size untouched).
    ///   3. Completes without throwing (partial-turn resume + subsequent turns).
    /// </summary>
    [Fact]
    public async Task Sandbox_Resume_FromPostCombatMain_NoReshuffle_OriginalsUntouched()
    {
        using var game = new TestGame();
        var (alice, bob) = SimResumeBoards.VanillaMidGame(game);

        // Capture original library instance-id order BEFORE building the sandbox.
        var aliceLibBefore = alice.Zones.GetZone(ZoneType.Library).GetCards()
            .Select(c => c.InstanceId).ToList();
        var aliceLifeBefore = alice.LifeTotal;

        var sandbox = SandboxGame.From(
            new[] { alice, bob },
            rng: new GameRandom(1),
            agentFactory: _ => new DeterministicBotAgent());

        // ResumeAsync is the method under test — won't compile until implemented.
        await sandbox.ResumeAsync(
            resumePhase: PhaseStateType.PostCombatMain,
            activePlayer: sandbox.State.PlayerFor(alice),
            turnNumber: 4,
            maxTurns: 7,
            ct: default);

        // sandbox ran on CLONES; originals must be untouched.
        // Library order MUST be identical — no reshuffle happened.
        alice.Zones.GetZone(ZoneType.Library).GetCards()
            .Select(c => c.InstanceId)
            .Should().Equal(aliceLibBefore,
                because: "ResumeAsync must not reshuffle libraries");

        alice.LifeTotal.Should().Be(aliceLifeBefore,
            because: "sandbox mutations never reach the originals");
    }
}

/// <summary>
/// Shared board factory for SandboxResumeTests. Builds a minimal mid-game
/// position: two players, a couple of vanilla creatures + a land on each
/// battlefield, ~15 Forests in each library.
/// </summary>
internal static class SimResumeBoards
{
    public static (Player Alice, Player Bob) VanillaMidGame(TestGame game)
    {
        var alice = game.Alice;
        var bob   = game.Bob;

        // Put a couple of vanilla creatures on each battlefield.
        game.Place(alice, new Creature("Grizzly Bears",    "1G", 2, 2));
        game.Place(alice, new Creature("Llanowar Elves",   "G",  1, 1));
        game.Place(bob,   new Creature("Eager First-Year", "1W", 1, 2));
        game.Place(bob,   new Creature("Elvish Mystic",    "G",  1, 1));

        // A land on each battlefield.
        game.Place(alice, new Land("Forest"));
        game.Place(bob,   new Land("Plains"));

        // ~15 Forests in each library (gives the engine cards to draw).
        for (var i = 0; i < 15; i++)
        {
            game.Place(alice, new Land("Forest"), ZoneType.Library);
            game.Place(bob,   new Land("Forest"), ZoneType.Library);
        }

        return (alice, bob);
    }
}
