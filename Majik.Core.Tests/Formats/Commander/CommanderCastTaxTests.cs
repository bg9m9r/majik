using FluentAssertions;
using Majik.Core.Costs;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Formats.Commander;

/// <summary>#4769 — CR 903.8 / 118.9d, the parts a wire game does not reach:
/// the tax on an alternative cost, and who may cast from a command zone.</summary>
public class CommanderCastTaxTests
{
    private const string Isamaru = "Isamaru, Hound of Konda";

    private static TestGame Table() => new(format: GameFormat.Commander,
        alice: new(Commanders: [Isamaru]), bob: new(Commanders: ["Griselbrand"]));

    [Fact]
    public async Task TheTax_IsOnTopOfAnAlternativeCost_AndOnlyInTheCommandZone()
    {
        using var game = Table();
        await game.EnterAsync(game.Alice, "Plains");
        var isamaru = game.CommandersOf(game.Alice).Single();
        var free = new FlashbackAlternativeCost(ManaCost.Zero);
        string Free() => CostReduction.TotalCost(isamaru, game.Alice, game.Players, free).ToBraceString();

        Free().Should().Be("{0}", "nothing has been cast yet");
        await game.BeginStepAsync(Majik.Core.StateMachine.StepStateType.PreCombatMain);
        (await game.CastAsync(game.Alice, isamaru)).Should().BeTrue();
        CostReduction.TotalCost(isamaru, game.Alice, game.Players, free).IsZero
            .Should().BeTrue("a commander on the stack is not being cast from the command zone");
        await game.ResolveAsync();

        game.Game.Services.Zones.MoveCard(isamaru, ZoneType.Battlefield, ZoneType.Command);

        Free().Should().Be("{2}", "CR 118.9d: an additional cost applies to an alternative cost");
    }

    [Fact]
    public async Task AnotherPlayer_CannotCastItFromTheCommandZone()
    {
        using var game = Table();
        await game.EnterAsync(game.Bob, "Plains");
        var isamaru = game.CommandersOf(game.Alice).Single();
        await game.BeginStepAsync(Majik.Core.StateMachine.StepStateType.PreCombatMain);

        (await game.CastAsync(game.Bob, isamaru)).Should().BeFalse("CR 903.8: only its owner");

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Game.Commanders.CastsFromCommandZone(
            game.Game.Commanders.Of(game.Alice).Single().Card, game.Bob.Id).Should().Be(0);
    }
}
