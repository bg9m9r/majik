using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 104.1 / 104.2a — "A game ends immediately when a player wins"; "A player
/// still in the game wins the game if that player's opponents have all left
/// the game. This happens immediately."
///
/// Regression for the dominant live-match crash after the MCTS bot went live:
/// in a Burn matchup two burn spells sit on the stack, the first resolves for
/// lethal, the CR 704.5a SBA sweep marks the target lost — and the priority
/// loop USED TO march on and resolve the second spell into a player who had
/// already left the game (CR 800.4a), crashing the match with
/// "Cannot lose life after losing the game" (Player.LoseLife's guard; ~150
/// call sites reach it, many not routed through the guarded
/// OracleSpellBinder.DealDamage funnel).
///
/// The fix is layered:
///   (a) PRIMARY — PriorityLoop halts after each resolution + SBA sweep when
///       at most one player remains (these tests pin the halt: the second
///       spell must still be ON the stack, unresolved), and TurnDriver stops
///       advancing phases for a finished game.
///   (b) BACKSTOP — Player.LoseLife / GainLife on an already-lost player are
///       graceful no-ops instead of throws (see PlayerTests).
/// </summary>
public class GameOverHaltsResolutionTests
{
    /// <summary>
    /// The exact live-crash shape: two burn spells on the stack, the first is
    /// lethal. After it resolves and the SBA sweep marks the defender lost,
    /// the game is over (CR 104.1 / 104.2a) — the loop must return without
    /// resolving the second spell (which would otherwise call LoseLife on a
    /// player who has left the game, CR 800.4a).
    /// </summary>
    [Fact]
    public async Task SecondBurnSpell_AfterLethalFirst_DoesNotResolve_NoCrash()
    {
        var game = new TestGame(bob: new(Life: 3));
        var alice = game.Alice;
        var bob = game.Bob;
        var stack = game.Services.Stack;

        // Two burn spells, both Alice's, both calling Player.LoseLife
        // DIRECTLY — deliberately NOT via the (guarded)
        // OracleSpellBinder.DealDamage funnel, modelling the many factory /
        // trigger call sites that hit LoseLife straight.
        var secondCard = new Instant("Bolt (second)", "R") { Owner = alice };
        var secondResolved = false;
        IEffect[] secondEffects =
        {
            Fx.Inline("3 damage to Bob", () => { secondResolved = true; bob.LoseLife(3); }),
        };

        var lethalCard = new Instant("Bolt (lethal)", "R") { Owner = alice };
        IEffect[] lethalEffects = { Fx.Inline("3 damage to Bob", () => bob.LoseLife(3)) };

        // LIFO — push the second spell first so the lethal one resolves first.
        game.PushSpell(alice, secondCard, secondEffects);
        game.PushSpell(alice, lethalCard, lethalEffects);

        var act = async () => await game.ResolveAsync();

        await act.Should().NotThrowAsync(
            "the game ends immediately when Bob loses (CR 104.1) — nothing may " +
            "resolve into a departed player (CR 800.4a)");

        bob.HasLost.Should().BeTrue("the lethal bolt + SBA sweep ended the game");
        bob.LifeTotal.Should().Be(0, "only the lethal bolt's 3 damage applied");
        secondResolved.Should().BeFalse(
            "CR 104.1 — the game ended before the second spell could resolve");
        stack.IsEmpty.Should().BeFalse(
            "the halt is the fix: the second spell stays on the stack, unresolved, " +
            "when the game ends (CR 104.1) — it must not be popped and run");
    }

    /// <summary>
    /// Control: with a NON-lethal first spell the round proceeds normally and
    /// both spells resolve — the game-over halt fires only when the game is
    /// actually over.
    /// </summary>
    [Fact]
    public async Task BothSpells_Resolve_WhenNeitherIsLethal()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var stack = game.Services.Stack;

        var firstCard = new Instant("Bolt A", "R") { Owner = alice };
        IEffect[] firstEffects = { Fx.Inline("3 damage to Bob", () => bob.LoseLife(3)) };
        var secondCard = new Instant("Bolt B", "R") { Owner = alice };
        IEffect[] secondEffects = { Fx.Inline("3 damage to Bob", () => bob.LoseLife(3)) };

        game.PushSpell(alice, firstCard, firstEffects);
        game.PushSpell(alice, secondCard, secondEffects);

        await game.ResolveAsync();

        bob.HasLost.Should().BeFalse();
        bob.LifeTotal.Should().Be(14, "both bolts resolved normally (20 - 3 - 3)");
        stack.IsEmpty.Should().BeTrue("the round only ends when the stack is empty");
    }
}
