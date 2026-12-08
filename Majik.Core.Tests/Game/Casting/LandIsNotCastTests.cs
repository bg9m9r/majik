using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game.Casting;

/// <summary>
/// CR 305.9 — a land is played, never cast. An exile play permission stamps the
/// cast half on a land too, so the cast steps refuse it themselves: casting it
/// would put it onto the battlefield past the land play (#4867).
/// </summary>
public class LandIsNotCastTests
{
    [Fact]
    public async Task ALandWithAnExilePermission_CannotBeCast()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var swamp = (Card)game.Place(alice, "Swamp", ZoneType.Exile);
        ExilePlayPermission.Grant(swamp, alice, ManaCost.Zero);
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var ctx = new GameContext(alice, game.Players, alice, 1, StepStateType.PreCombatMain, game.Services.Stack);

        var cast = () => flow.CastAsync(
            alice, swamp, SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()), new ScriptedAgent(), ctx,
            alternativeCost: new ExileCastAlternativeCost("Cast Swamp from exile", ManaCost.Zero));

        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*CR 305.9*");
        swamp.Zone.Should().Be(ZoneType.Exile);
        game.Services.Stack.Count.Should().Be(0);
    }
}
