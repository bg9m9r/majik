using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;
using Enchantment = Majik.Core.Cards.Enchantment;

public class AttachedBoostTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void HolyStrength_Aura_Grants_PlusOnePlusTwo()
    {
        var svc = _game.Services.Effects;
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        var aura = _game.Place(_alice, new Enchantment("Holy Strength", "W",
            subtypes: new[] { CardSubtype.Aura }));
        aura.AttachTo(bear);
        svc.Register(new AttachedBoostEffect(aura, power: 1, toughness: 2));

        bear.Power.Should().Be(3);
        bear.Toughness.Should().Be(4);
    }

    [Fact]
    public void Aura_Unattached_NoEffect()
    {
        var svc = _game.Services.Effects;
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        var aura = _game.Place(_alice, new Enchantment("Holy Strength", "W",
            subtypes: new[] { CardSubtype.Aura }));
        svc.Register(new AttachedBoostEffect(aura, power: 1, toughness: 2));

        bear.Power.Should().Be(2);
        bear.Toughness.Should().Be(2);
    }

    [Fact]
    public void Equipment_GrantsPowerAndKeyword()
    {
        var svc = _game.Services.Effects;
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        var sword = _game.Place(_alice, new Artifact("Sword of Strength", "3",
            subtypes: new[] { CardSubtype.Equipment }));
        sword.AttachTo(bear);
        svc.Register(new AttachedBoostEffect(sword,
            power: 2, toughness: 2,
            grantedKeywords: new[] { "First strike" }));

        bear.Power.Should().Be(4);
        bear.Toughness.Should().Be(4);
        CombatAbilities.HasFirstStrike(bear).Should().BeTrue();
    }

    [Fact]
    public void Equipment_TransfersBoost_WhenReEquipped()
    {
        var svc = _game.Services.Effects;
        var bear1 = _game.Place(_alice, new Creature("Bear1", "1G", 2, 2));
        var bear2 = _game.Place(_alice, new Creature("Bear2", "1G", 2, 2));
        var sword = _game.Place(_alice, new Artifact("Sword", "3",
            subtypes: new[] { CardSubtype.Equipment }));
        sword.AttachTo(bear1);
        svc.Register(new AttachedBoostEffect(sword, power: 2, toughness: 2));

        bear1.Power.Should().Be(4);
        bear2.Power.Should().Be(2);

        sword.AttachTo(bear2);

        bear1.Power.Should().Be(2);
        bear2.Power.Should().Be(4);
    }
}
