using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Rules.Sba;
using Majik.Core.Rules.Sba.Checks;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Rules.Sba;

/// <summary>
/// CR 301.5c, 704.5n — an Equipment equips only a creature, and an Equipment that is also a creature
/// can't equip one (Karn, the Great Creator's +1 animating an opponent's attached Equipment). Attached
/// illegally, it becomes unattached and stays on the battlefield.
/// </summary>
public sealed class EquipmentAttachmentLegalityTests
{
    private readonly Player _alice = new("Alice", 20);

    private (Permanent Equipment, Creature Bearer) Equipped()
    {
        var equipment = (Permanent)NamedCardFactory.Create("Bonesplitter", _alice);
        equipment.Controller = _alice;
        equipment.Zone = ZoneType.Battlefield;
        var bearer = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = _alice, Controller = _alice, Zone = ZoneType.Battlefield };
        equipment.AttachTo(bearer);
        return (equipment, bearer);
    }

    private bool Run(params ICard[] cards) =>
        new AttachmentLegalityCheck().Execute(new SbaContext(new[] { _alice }, cards, null, null, null, null));

    [Fact]
    public void AnEquipmentOnACreature_StaysAttached()
    {
        var (equipment, bearer) = Equipped();
        Run(equipment, bearer).Should().BeFalse();
        equipment.AttachedTo.Should().BeSameAs(bearer);
    }

    [Fact]
    public void AnEquipmentThatBecomesACreature_BecomesUnattached_AndStaysOnTheBattlefield()
    {
        var (equipment, bearer) = Equipped();
        equipment.AddCardType(CardType.Creature);
        Run(equipment, bearer).Should().BeTrue();
        equipment.AttachedTo.Should().BeNull("CR 301.5c: an Equipment that's also a creature can't equip a creature");
        equipment.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void AnEquipmentOnAPermanentThatIsNoLongerACreature_BecomesUnattached()
    {
        var (equipment, bearer) = Equipped();
        bearer.RemoveCardType(CardType.Creature);
        Run(equipment, bearer).Should().BeTrue();
        equipment.AttachedTo.Should().BeNull("CR 704.5n: attached to an illegal permanent");
    }
}
