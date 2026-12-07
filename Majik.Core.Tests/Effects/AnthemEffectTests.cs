using FluentAssertions;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;
using Enchantment = Majik.Core.Cards.Enchantment;

/// <summary>
/// Glorious Anthem (CR 613, Layer 7c): "Creatures you control get +1/+1."
/// Static effect — applies while source on battlefield.
/// </summary>
public class AnthemEffectTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void Anthem_BuffsAliceCreatures_NotBobs()
    {
        var svc = _game.Services.Effects;

        var anthem = _game.Place(_alice, new Enchantment("Glorious Anthem", "1WW"));

        var aliceBear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        var bobBear = _game.Place(_bob, new Creature("Bear", "1G", 2, 2));

        svc.Register(new AnthemEffect(source: anthem, controller: _alice));

        aliceBear.Power.Should().Be(3);
        aliceBear.Toughness.Should().Be(3);
        bobBear.Power.Should().Be(2);
        bobBear.Toughness.Should().Be(2);
    }

    [Fact]
    public void Anthem_ExpiresWhenSourceLeavesBattlefield()
    {
        var svc = _game.Services.Effects;
        var anthem = _game.Place(_alice, new Enchantment("Glorious Anthem", "1WW"));

        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        svc.Register(new AnthemEffect(anthem, _alice));
        bear.Power.Should().Be(3);

        // Source leaves battlefield → effect inactive
        _game.Services.Zones.MoveCard(anthem, ZoneType.Battlefield, ZoneType.Graveyard);
        bear.Power.Should().Be(2);
    }

    /// <summary>
    /// Layer 7c effect: while source is on the battlefield, all creatures the
    /// controller controls get +1/+1.
    /// </summary>
    private sealed class AnthemEffect : ContinuousEffect
    {
        private readonly Majik.Core.Cards.ICard _source;
        private readonly Player _controller;
        public AnthemEffect(Majik.Core.Cards.ICard source, Player controller)
        {
            _source = source; _controller = controller;
        }
        public override Layer Layer => Layer.PT_Modify;
        public override bool IsActive() => _source.Zone == ZoneType.Battlefield;
        public override bool AppliesTo(Creature c) => ReferenceEquals(c.Controller, _controller);
        public override void Apply(CreatureCharacteristics chars)
        {
            chars.Power += 1;
            chars.Toughness += 1;
        }
    }
}
