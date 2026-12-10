using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

public class SBARegenerationIntegrationTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void LethalDamage_WithRegenerationShield_DoesNotDie()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        bear.TakeDamage(3); // lethal — 3 ≥ toughness 2

        var bus = _game.Services.Replacements;
        bus.Register(new RegenerationShieldEffect(bear));
        var sba = _game.Services.StateBasedActions;

        sba.CheckStateBasedActions(new[] { _alice }, new[] { (ICard)bear });

        bear.Zone.Should().Be(ZoneType.Battlefield);
        bear.IsTapped.Should().BeTrue();
        bear.Damage.Should().Be(0);
    }

    [Fact]
    public void LethalDamage_NoShield_Dies()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        bear.TakeDamage(3);
        var bus = _game.Services.Replacements;
        var sba = _game.Services.StateBasedActions;

        sba.CheckStateBasedActions(new[] { _alice }, new[] { (ICard)bear });
        bear.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void RegenerationShield_IsOneShot_SecondLethalKills()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        var bus = _game.Services.Replacements;
        bus.Register(new RegenerationShieldEffect(bear));
        var sba = _game.Services.StateBasedActions;

        bear.TakeDamage(3);
        sba.CheckStateBasedActions(new[] { _alice }, new[] { (ICard)bear });
        bear.Zone.Should().Be(ZoneType.Battlefield); // saved

        bear.TakeDamage(3);
        sba.CheckStateBasedActions(new[] { _alice }, new[] { (ICard)bear });
        bear.Zone.Should().Be(ZoneType.Graveyard); // shield consumed
    }
}
