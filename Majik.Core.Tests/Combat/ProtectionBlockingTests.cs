using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Majik.TestSupport;

public class ProtectionBlockingTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void AttackerProtectedFromRed_CannotBeBlockedByRedCreature()
    {
        var whiteKnight = _game.Place(_alice, new Creature("White Knight", "WW", 2, 2)
        { Owner = _alice, Controller = _alice });
        whiteKnight.AddAbility(new ProtectionAbility("red"));

        var redBlocker = _game.Place(_bob, new Creature("Red Bear", "1R", 2, 2)
        { Owner = _bob, Controller = _bob });

        var v = new CombatValidator();
        var attacker = new Attacker(whiteKnight, _bob);

        v.CanBlock(redBlocker, attacker, _bob).Should().BeFalse();
    }

    [Fact]
    public void AttackerProtectedFromRed_CanBeBlockedByGreenCreature()
    {
        var whiteKnight = _game.Place(_alice, new Creature("White Knight", "WW", 2, 2)
        { Owner = _alice, Controller = _alice });
        whiteKnight.AddAbility(new ProtectionAbility("red"));

        var greenBlocker = _game.Place(_bob, new Creature("Green Bear", "1G", 2, 2)
        { Owner = _bob, Controller = _bob });

        var v = new CombatValidator();
        var attacker = new Attacker(whiteKnight, _bob);
        v.CanBlock(greenBlocker, attacker, _bob).Should().BeTrue();
    }
}
