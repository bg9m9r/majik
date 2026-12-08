using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// Step 7.1 (#4598) — in real games the pool is its units (CR 106.4): each
/// unit of mana says what it is, which object made it (CR 106.3) and how long
/// it lasts (CR 500.4), whichever way it was made: a mana ability, a
/// resolving spell, a resolving triggered ability.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ManaUnitsInAGameTests
{
    [Fact]
    public async Task ALandTappedForMana_AddsOneUnit_FromThatLand_ThatLastsTheStep()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Forest"]), new Seat());
        var forest = (Card)t.In(t.Alice, ZoneType.Battlefield, "Forest");
        IReadOnlyList<ManaUnit>? units = null;

        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(forest.InstanceId, "G"),
            () => { units = t.Alice.ManaPool.Units; return null; }));

        t.Problems.Should().BeEmpty();
        units.Should().Equal(new ManaUnit(ManaColor.Green, forest.Ref, null, null, ManaDuration.Step));
    }

    [Fact]
    public async Task ARitualsMana_IsUnitsFromTheSpell()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Dark Ritual"], Battlefield: ["Swamp"]), new Seat());
        var ritual = t.In(t.Alice, ZoneType.Hand, "Dark Ritual");
        var swamp = (Card)t.In(t.Alice, ZoneType.Battlefield, "Swamp");
        IReadOnlyList<ManaUnit>? units = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ritual),
            () => { units = t.Alice.ManaPool.Units; return null; }));

        t.Problems.Should().BeEmpty();
        units.Should().HaveCount(3, "the Swamp's {B} paid for the ritual, which added {B}{B}{B}");
        units.Should().OnlyContain(u => u.Color == ManaColor.Black && u.Lasts == ManaDuration.Step
            && u.Source.CardId == ritual.InstanceId && u.Source != swamp.Ref);
    }

    [Fact]
    public async Task ATriggeredAbilitysMana_IsUnitsFromItsSource()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Burning-Tree Emissary"], Battlefield: ["Mountain", "Forest"]),
            new Seat());
        var emissary = t.In(t.Alice, ZoneType.Hand, "Burning-Tree Emissary");
        IReadOnlyList<ManaUnit>? units = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(emissary),
            () => { units = t.Alice.ManaPool.Units; return null; }));

        t.Problems.Should().BeEmpty();
        emissary.Zone.Should().Be(ZoneType.Battlefield);
        units!.Select(u => u.Color).Should().BeEquivalentTo([ManaColor.Red, ManaColor.Green]);
        units.Should().OnlyContain(u => u.Source == ((Card)emissary).Ref && u.Lasts == ManaDuration.Step);
    }
}
