using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;
using Enchantment = Majik.Core.Cards.Enchantment;

public class AttachmentSBATests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private StateBasedActions _sba => _game.Services.StateBasedActions;

    [Fact]
    public void Aura_BearerLeavesBattlefield_GoesToGraveyard()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        var aura = _game.Place(_alice, new Enchantment("Holy Strength", "W",
            subtypes: new[] { CardSubtype.Aura }));
        aura.AttachTo(bear);

        // Bearer dies.
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { aura, bear });

        aura.Zone.Should().Be(ZoneType.Graveyard);
        aura.AttachedTo.Should().BeNull();
    }

    [Fact]
    public void Equipment_BearerLeavesBattlefield_UnattachesButStays()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        var sword = _game.Place(_alice, new Artifact("Sword", "2",
            subtypes: new[] { CardSubtype.Equipment }));
        sword.AttachTo(bear);

        // Bearer dies.
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { sword, bear });

        sword.Zone.Should().Be(ZoneType.Battlefield); // stays
        sword.AttachedTo.Should().BeNull(); // unattaches
    }

    [Fact]
    public void Aura_StillLegallyAttached_NoSBAAction()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        var aura = _game.Place(_alice, new Enchantment("Holy Strength", "W",
            subtypes: new[] { CardSubtype.Aura }));
        aura.AttachTo(bear);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { aura, bear });

        aura.Zone.Should().Be(ZoneType.Battlefield);
        aura.AttachedTo.Should().BeSameAs(bear);
    }
}
