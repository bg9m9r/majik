using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData.Factories;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4724: "Whenever you gain life, target opponent loses that much life" chooses
/// ONE opponent (CR 603.3d / 115.1) on Vito, Thorn of the Dusk Rose and Enduring
/// Tenacity; Vito has no lifelink of his own and instead has "{3}{B}{B}: Creatures
/// you control gain lifelink until end of turn".
/// </summary>
public sealed class LifeDrainTargetsOneOpponentTests
{
    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    private async Task Gain(int amount)
    {
        _game.PushSpell(Alice, new Sorcery("Probe", "{0}"), new Effect("gain", () => Fx.GainLife(Alice, amount)));
        await _game.ResolveAsync();
    }

    [Theory]
    [InlineData("Vito, Thorn of the Dusk Rose")]
    [InlineData("Enduring Tenacity")]
    public async Task OnlyTheChosenOpponentLosesLife_InAThreePlayerGame(string watcher)
    {
        _game.Place(Alice, watcher);
        _game.Script(Alice).QueueTargets([Carol]);

        await Gain(4);

        Carol.LifeTotal.Should().Be(16, "the chosen opponent loses that much");
        Bob.LifeTotal.Should().Be(20, "the other opponent is not targeted");
    }

    [Fact]
    public async Task VitoAttackingAlone_GainsNoLife()
    {
        var game = new TestGame(alice: new(Deck: ["Swamp"]), bob: new(Deck: ["Swamp"]), carol: new(Deck: ["Swamp"]));
        var vito = (Creature)game.Place(game.Alice, "Vito, Thorn of the Dusk Rose");
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(vito, game.Bob)]));

        await game.RunTurnAsync(game.Alice);

        game.Bob.LifeTotal.Should().Be(19);
        game.Alice.LifeTotal.Should().Be(20, "Vito has no lifelink");
        game.Carol.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task VitoActivation_GivesLifelink_AndTheLifelinkHitDrainsTheChosenOpponent()
    {
        var game = new TestGame(alice: new(Deck: ["Swamp"]), bob: new(Deck: ["Swamp"]), carol: new(Deck: ["Swamp"]));
        var vito = (Creature)game.Place(game.Alice, "Vito, Thorn of the Dusk Rose");
        var child = (Creature)game.Place(game.Alice, "Child of Night"); // 2/1
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "3BB");

        var ability = vito.Abilities.OfType<ActivatedAbility>().Single();
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue(
            string.Join("; ", game.Script(game.Alice).ActionsReversed));
        await game.ResolveAsync();

        game.Script(game.Alice).QueueTargets([game.Carol]);
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(child, game.Bob)]));
        await game.RunTurnAsync(game.Alice);

        game.Bob.LifeTotal.Should().Be(18);
        game.Alice.LifeTotal.Should().Be(22, "the granted lifelink gains 2");
        game.Carol.LifeTotal.Should().Be(18, "the chosen opponent loses that much, once");
    }
}
