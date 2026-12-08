using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Tests.Formats.Commander;
using Majik.TestSupport;
using Xunit;

/// <summary>
/// CR 903.10a / 704.6c — the game counts the combat damage each commander deals
/// to each player, and 21 from one commander loses the game. Three seats: the
/// count is per player, not "the opponent's".
/// </summary>
public class CommanderDamageInCombatTests
{
    private readonly TestGame _game = CommanderGameSetupTests.Table(seats: 3, library: 3);
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private async Task<Permanent> AttackBobWith(Permanent attacker)
    {
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(attacker, Bob)]));
        _game.Script(Bob).QueueBlockers(BlockPlan.None);
        await _game.RunTurnAsync(Alice);
        return attacker;
    }

    [Fact]
    public async Task AnUnblockedCommander_HasItsCombatDamageCounted_ForThePlayerItHit()
    {
        // Isamaru, 2/2, on the battlefield since an earlier turn.
        var commander = (Permanent)_game.Place(Alice, _game.CommandersOf(Alice)[0]);

        await AttackBobWith(commander);

        Bob.LifeTotal.Should().Be(38);
        var state = _game.Game.Commanders;
        state.CombatDamageDealt(commander.InstanceId, Bob.Id).Should().Be(2);
        state.CombatDamageDealt(commander.InstanceId, _game.Carol.Id).Should().Be(0);
        state.CountedPairs.Should().Equal((commander.InstanceId, Bob.Id));
        Bob.HasLost.Should().BeFalse();
    }

    [Fact]
    public async Task TheTwentyFirstCombatDamageFromOneCommander_LosesTheGame()
    {
        var commander = (Permanent)_game.Place(Alice, _game.CommandersOf(Alice)[0]);
        _game.Game.Commanders.NoteCombatDamage(commander, Bob, 19);

        await AttackBobWith(commander);

        Bob.LifeTotal.Should().Be(38, "the loss is commander damage, not life");
        Bob.HasLost.Should().BeTrue("CR 704.6c");
        _game.Carol.HasLost.Should().BeFalse();
    }

    [Fact]
    public async Task CombatDamageFromACreatureThatIsNotACommander_IsNotCounted()
    {
        var bears = (Permanent)_game.Place(Alice, "Grizzly Bears");

        await AttackBobWith(bears);

        Bob.LifeTotal.Should().Be(38);
        _game.Game.Commanders.CountedPairs.Should().BeEmpty();
    }

    [Fact]
    public void TwentyOneFromOneCommander_IsLostOnTheStateBasedActionCheck_TwentyIsNot()
    {
        var commander = _game.CommandersOf(Alice)[0];
        var other = _game.CommandersOf(_game.Carol)[0];
        var lost = _game.Record<PlayerLostEvent>();
        var state = _game.Game.Commanders;

        // CR 903.10a: 21 from the same commander. 20 and 20 from two is not.
        state.NoteCombatDamage(commander, Bob, 20);
        state.NoteCombatDamage(other, Bob, 20);
        _game.CheckStateBasedActions();
        Bob.HasLost.Should().BeFalse();

        state.NoteCombatDamage(commander, Bob, 1);
        Bob.HasLost.Should().BeFalse("the loss is a state-based action, not part of the damage");
        _game.CheckStateBasedActions();

        Bob.HasLost.Should().BeTrue("CR 704.6c");
        lost.Should().ContainSingle().Which.Player.Should().BeSameAs(Bob);
    }
}
