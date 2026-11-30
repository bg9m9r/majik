using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #3892 — CR 702.16c-d / 704.5m-n: a permanent that gains protection from a
/// quality of an Aura or Equipment attached to it makes that attachment
/// illegal. The Aura is put into its owner's graveyard; the Equipment becomes
/// unattached and stays on the battlefield. The colour case is proven here
/// because an Aura cast in a real game is not attached yet (#3851); the
/// artifact case is proven in a real game in ProtectionInAGameTests.
/// </summary>
public class ProtectionAttachmentTests
{
    private readonly EventBus _bus = new();
    private readonly ZoneService _zones;
    private readonly Player _alice = new("Alice", 20);

    public ProtectionAttachmentTests() => _zones = new ZoneService(_bus);

    private T Put<T>(T p) where T : Permanent
    {
        p.SetOwner(_alice); p.SetController(_alice);
        p.SetZone(ZoneType.Hand); _alice.Zones.Hand.AddCard(p);
        _zones.MoveCard(p, ZoneType.Hand, ZoneType.Battlefield, _alice);
        return p;
    }

    private void RunSbas()
    {
        var sba = new Majik.Core.Rules.StateBasedActions(_bus, _zones);
        for (var i = 0; i < 2; i++)
            sba.CheckStateBasedActions(new[] { _alice }, _alice.Zones.Battlefield.GetCards().ToList());
    }

    [Theory]
    [InlineData("white", true)]
    [InlineData("red", false)]
    public void GainingProtectionFromWhite_PutsPacifismIntoTheGraveyard_TheEquipmentStays(string quality, bool falls)
    {
        var bear = Put(new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var pacifism = Put(PacifismFactory.Create(_alice));
        var bonesplitter = Put(new Artifact("Bonesplitter", "{1}", subtypes: new[] { CardSubtype.Equipment }));
        pacifism.AttachTo(bear);
        bonesplitter.AttachTo(bear);
        RunSbas();
        pacifism.AttachedTo.Should().BeSameAs(bear, "the attachment is legal before protection");

        // As Brave the Elements or Sword of War and Peace would grant.
        bear.AddAbility(new ProtectionAbility(quality));
        RunSbas();

        if (falls)
        {
            pacifism.Zone.Should().Be(ZoneType.Graveyard, "protection from white: a white Aura can't enchant it (CR 702.16c, 704.5m)");
        }
        else
        {
            pacifism.AttachedTo.Should().BeSameAs(bear, "protection from red doesn't affect a white Aura");
        }
        bonesplitter.AttachedTo.Should().BeSameAs(bear, "colorless Equipment is not affected by protection from a colour");
    }

    [Fact]
    public void GainingProtectionFromArtifacts_UnattachesEquipment_ItStaysOnTheBattlefield()
    {
        var bear = Put(new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var bonesplitter = Put(new Artifact("Bonesplitter", "{1}", subtypes: new[] { CardSubtype.Equipment }));
        bonesplitter.AttachTo(bear);

        bear.AddAbility(new ProtectionAbility("artifacts"));
        RunSbas();

        bonesplitter.AttachedTo.Should().BeNull("CR 704.5n");
        bonesplitter.Zone.Should().Be(ZoneType.Battlefield);
    }
}
