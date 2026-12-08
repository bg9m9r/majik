using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

public class LayerSystemExtensionsTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // ---------- Layer 1: Copy ----------

    [Fact]
    public void CopyEffect_CopiesBasePT()
    {
        var svc = _game.Services.Effects;
        var hillGiant = _game.Place(_alice, new Creature("Hill Giant", "3R", 3, 3,
            subtypes: new[] { CardSubtype.Beast }));
        var clone = _game.Place(_alice, new Creature("Clone", "3U", 0, 0));

        svc.Register(new CopyEffect(clone, hillGiant));

        clone.Power.Should().Be(3);
        clone.Toughness.Should().Be(3);
    }

    [Fact]
    public void CopyEffect_PrecedesPumpAt7c()
    {
        var svc = _game.Services.Effects;
        var hillGiant = _game.Place(_alice, new Creature("Hill Giant", "3R", 3, 3));
        var clone = _game.Place(_alice, new Creature("Clone", "3U", 0, 0));
        svc.Register(new CopyEffect(clone, hillGiant));
        // +1/+1 counter — applied last at 7c.
        clone.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne);

        clone.Power.Should().Be(4);
        clone.Toughness.Should().Be(4);
    }

    // ---------- Layer 2: Control change ----------

    [Fact]
    public void ControlChangeEffect_RemapsController()
    {
        var svc = _game.Services.Effects;
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        svc.Register(new ControlChangeEffect(bear, _bob));

        svc.EffectiveController(bear).Should().BeSameAs(_bob);
    }

    [Fact]
    public void ControlChangeEffect_Inactive_FallsBackToBaseController()
    {
        var svc = _game.Services.Effects;
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        var swap = new ControlChangeEffect(bear, _bob);
        svc.Register(swap);
        svc.EffectiveController(bear).Should().BeSameAs(_bob);

        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard); // effect's IsActive checks zone
        svc.EffectiveController(bear).Should().BeSameAs(_alice);
    }

    // ---------- Layer 4: Type-add ----------

    [Fact]
    public void TypeAddEffect_AddsSubtype()
    {
        var svc = _game.Services.Effects;
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2,
            subtypes: new[] { CardSubtype.Beast }));

        svc.Register(TypeEffects.AddSubtype(bear, CardSubtype.Goblin));

        var chars = svc.Compute(bear);
        chars.Subtypes.Should().Contain(CardSubtype.Goblin);
        chars.Subtypes.Should().Contain(CardSubtype.Beast);
    }
}
