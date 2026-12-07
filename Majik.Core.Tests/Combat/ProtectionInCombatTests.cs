using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Majik.TestSupport;

public class ProtectionInCombatTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public async Task BlockedByProtectionFromRed_PreventsRedAttackerDamage()
    {
        // 3 toughness: it survives the knight's 2 damage (CR 704.5g), which the
        // test reads off it below.
        var redAttacker = _game.Place(_alice, new Creature("Red Bear", "1R", 2, 3)
        { Owner = _alice, Controller = _alice });
        var whiteKnight = new Creature("White Knight", "WW", 2, 2)
        { Owner = _bob, Controller = _bob };
        _game.Place(_bob, whiteKnight);
        whiteKnight.AddAbility(new ProtectionAbility("red"));

        var bus = _game.Services.EventBus;
        var sba = _game.Services.StateBasedActions;
        var combat = _game.Services.Combat;

        var attackerAgent = new ScriptedAgent();
        attackerAgent.QueueAttackers(new CombatPlan(new[]
        {
            new Majik.Core.Players.Agents.AttackerDeclaration(redAttacker, _bob),
        }));
        var defenderAgent = new ScriptedAgent();
        defenderAgent.QueueBlockers(new BlockPlan(new[]
        {
            new Majik.Core.Players.Agents.BlockerDeclaration(whiteKnight, redAttacker),
        }));

        await combat.RunCombatAsync(_alice, _bob, attackerAgent, defenderAgent,
            new[] { redAttacker },
            new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, null, _game.Services.Stack));

        // Red attacker's damage prevented; white knight survives and deals back.
        whiteKnight.Damage.Should().Be(0);
        whiteKnight.Zone.Should().Be(ZoneType.Battlefield);
        redAttacker.Damage.Should().Be(2); // hit by knight's power
    }
}
