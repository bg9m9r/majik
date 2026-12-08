using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.TestSupport;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// Shared minimal game world for the central-targeting tests: two players,
/// one creature + one planeswalker on the caster's battlefield, and one
/// instant spell on the stack. Built from real engine objects (no mocks) so
/// <see cref="Majik.Core.Targeting.TargetCandidateService.GatherCandidates"/>
/// enumerates exactly the zones it reads in production.
/// </summary>
internal static class TargetingTestWorld
{
    public static (GameContext ctx, Player caster) Build()
    {
        var game = new TestGame();
        game.Place(game.Alice, new Creature("Grizzly Bears", "1G", 2, 2));
        game.Place(game.Alice, new Planeswalker("Test Walker", "3W", 4));
        game.PushSpell(game.Bob, new Instant("Lightning Bolt", "R"));
        return (game.Context(), game.Alice);
    }
}
