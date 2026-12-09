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

    [Fact]
    public async Task FerventChampion_DoesNotReduceAnEquipThatTargetsAnotherCreature()
    {
        var t = Table("Fervent Champion", "Grizzly Bears");

        (await EquipHammerOnto(t, "Grizzly Bears")).Should().Be(8);
    }

    [Fact]
    public async Task PuresteelPaladin_WithoutThreeArtifacts_LeavesThePrintedCost()
    {
        var t = Table("Puresteel Paladin", "Ornithopter");

        (await EquipHammerOnto(t, "Puresteel Paladin")).Should().Be(8);
    }

    /// <summary>Mask of Memory (equip {1}) and Ghostfire Blade (equip {3}, with
    /// its own discount) were built without the shared cost provider.</summary>
    [Theory]
    [InlineData("Mask of Memory", "Fervent Champion", 0)]
    [InlineData("Mask of Memory", "Puresteel Paladin", 0)]
    [InlineData("Mask of Memory", "Grizzly Bears", 1)]
    [InlineData("Ghostfire Blade", "Fervent Champion", 0)]
    [InlineData("Ghostfire Blade", "Puresteel Paladin", 0)]
    [InlineData("Ghostfire Blade", "Grizzly Bears", 3)]
    [InlineData("Ghostfire Blade", "Ornithopter", 1)]
    public async Task EveryEquipAbility_PaysTheModifiedCost(string equipment, string bearer, int lands)
    {
        // The Equipment and two Ornithopters are the three artifacts.
        string[] others = bearer == "Ornithopter" ? ["Ornithopter"] : [bearer, "Ornithopter", "Ornithopter"];
        var t = LiveTable.Create(
            new Seat(Battlefield: [equipment, .. others, .. Enumerable.Repeat("Wastes", 8)]),
            new Seat());

        (await EquipOnto(t, equipment, bearer)).Should().Be(lands);
    }

    private static LiveTable Table(params string[] creatures) => LiveTable.Create(
        new Seat(Battlefield: ["Colossus Hammer", .. creatures, .. Enumerable.Repeat("Wastes", 8)]),
        new Seat());

    private static Task<int> EquipHammerOnto(LiveTable t, string bearer) =>
        EquipOnto(t, "Colossus Hammer", bearer);

    /// <summary>Activates <paramref name="equipment"/>'s equip ability on
    /// <paramref name="bearer"/> and returns how many lands paid for it.</summary>
    private static async Task<int> EquipOnto(LiveTable t, string equipment, string bearer)
    {
        var gear = (Permanent)t.In(t.Alice, ZoneType.Battlefield, equipment);
        var creature = t.In(t.Alice, ZoneType.Battlefield, bearer);
        t.PreferTargets.Add(creature.InstanceId);
        var tapped = -1;
        await t.RunAsync(t.InMain(
            () => new ActivateAbilityCommand(gear.InstanceId, gear.Abilities.OfType<EquipActivatedAbility>().Single().Id),
            () =>
            {
                tapped = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        gear.AttachedTo.Should().BeSameAs(creature);
        return tapped;
    }
}
