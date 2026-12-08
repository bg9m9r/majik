using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3802 — what changes an equip cost is on a permanent of one game (CR 702.6,
/// 118.7): both games here exist at once, and only the one with the permanent
/// pays less. Colossus Hammer's printed equip cost is {8}.
/// </summary>
public sealed class EquipCostsArePerGameTests
{
    [Fact]
    public async Task FerventChampion_ReducesTheEquipCost_InItsOwnGameOnly()
    {
        var with = Table("Fervent Champion");
        var without = Table("Grizzly Bears");

        (await EquipHammerOnto(with, "Fervent Champion")).Should().Be(5, "{8} less {3}");
        (await EquipHammerOnto(without, "Grizzly Bears")).Should().Be(8);
    }

    [Fact]
    public async Task PuresteelPaladin_GivesEquipZero_InItsOwnGameOnly()
    {
        // The Hammer and two Ornithopters are the three artifacts.
        var with = Table("Puresteel Paladin", "Ornithopter", "Ornithopter");
        var without = Table("Grizzly Bears", "Ornithopter", "Ornithopter");

        (await EquipHammerOnto(with, "Puresteel Paladin")).Should().Be(0);
        (await EquipHammerOnto(without, "Grizzly Bears")).Should().Be(8);
    }

    private static LiveTable Table(params string[] creatures) => LiveTable.Create(
        new Seat(Battlefield: ["Colossus Hammer", .. creatures, .. Enumerable.Repeat("Wastes", 8)]),
        new Seat());

    /// <summary>Activates the Hammer's equip ability on <paramref name="bearer"/>
    /// and returns how many lands paid for it.</summary>
    private static async Task<int> EquipHammerOnto(LiveTable t, string bearer)
    {
        var hammer = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Colossus Hammer");
        var creature = t.In(t.Alice, ZoneType.Battlefield, bearer);
        t.PreferTargets.Add(creature.InstanceId);
        var tapped = -1;
        await t.RunAsync(t.InMain(
            () => new ActivateAbilityCommand(hammer.InstanceId, hammer.Abilities.OfType<EquipActivatedAbility>().Single().Id),
            () =>
            {
                tapped = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        hammer.AttachedTo.Should().BeSameAs(creature);
        return tapped;
    }
}
