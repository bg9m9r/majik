using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.LayerMatrix;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5194 — "You may have [this] enter as a copy of …": as it enters (CR 614.12,
/// 707.5) its controller is offered exactly what the line names, and it enters as
/// the chosen object (CR 707.2) with the line's exceptions (CR 707.9).
///
/// <para>These prove the choice and the copy, not the cards whole, so none claims
/// a line: a copy still gets no static or "enters with" ability of what it copies
/// (CR 707.2, 707.5).</para>
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class EntersAsCopyInAGameTests
{
    private static readonly string[] Mana =
        ["Island", "Island", "Island", "Island", "Island", "Island", "Island", "Swamp"];

    private static readonly string[] Mine = ["Grizzly Bears", "Mind Stone", "Phyrexian Arena"];
    // Slippery Bogle has hexproof: the copy choice does not target (CR 115.1, 707.5), so it is offered.
    private static readonly string[] Theirs = ["Hill Giant", "Ornithopter", "Hada Freeblade", "Slippery Bogle", "Leyline of Sanctity"];

    private const string Creatures = "Grizzly Bears|Hill Giant|Ornithopter|Hada Freeblade|Slippery Bogle";

    [Theory]
    // card, offered, chosen, the copy's name, types, subtypes it has, power/toughness
    [InlineData("Clone", Creatures, "Hill Giant", "Hill Giant", "Creature", "Giant", "3/3")]
    [InlineData("Mirror Image", "Grizzly Bears", "Grizzly Bears", "Grizzly Bears", "Creature", "Bear", "2/2")]
    [InlineData("Phyrexian Metamorph", Creatures + "|Mind Stone", "Mind Stone", "Mind Stone", "Artifact", "", "")]
    [InlineData("Phyrexian Metamorph", Creatures + "|Mind Stone", "Hill Giant", "Hill Giant", "Artifact|Creature", "Giant", "3/3")]
    [InlineData("Waxen Shapethief", "Grizzly Bears|Mind Stone", "Mind Stone", "Mind Stone", "Artifact", "", "")]
    [InlineData("Sculpting Steel", "Mind Stone|Ornithopter", "Ornithopter", "Ornithopter", "Artifact|Creature", "Thopter", "0/2")]
    [InlineData("Copy Enchantment", "Phyrexian Arena|Leyline of Sanctity", "Phyrexian Arena", "Phyrexian Arena", "Enchantment", "", "")]
    [InlineData("Mirrormade", "Mind Stone|Ornithopter|Phyrexian Arena|Leyline of Sanctity", "Mind Stone", "Mind Stone", "Artifact", "", "")]
    [InlineData("Clever Impersonator", Creatures + "|Mind Stone|Phyrexian Arena|Leyline of Sanctity", "Phyrexian Arena", "Phyrexian Arena", "Enchantment", "", "")]
    [InlineData("Quicksilver Gargantuan", Creatures, "Grizzly Bears", "Grizzly Bears", "Creature", "Bear", "7/7")]
    [InlineData("Phantasmal Image", Creatures, "Hill Giant", "Hill Giant", "Creature", "Giant|Illusion", "3/3")]
    [InlineData("Jwari Shapeshifter", "Hada Freeblade", "Hada Freeblade", "Hada Freeblade", "Creature", "Ally", "0/1")]
    [InlineData("Glasspool Mimic", "Grizzly Bears", "Grizzly Bears", "Grizzly Bears", "Creature", "Bear|Shapeshifter|Rogue", "2/2")]
    [InlineData("Body Double", "Craw Wurm|Air Elemental", "Air Elemental", "Air Elemental", "Creature", "Elemental", "4/4")]
    public async Task ASpellThatEntersAsACopy_IsOfferedWhatItsLineNames_AndEntersAsTheChoice(
        string card, string offered, string chosen, string name, string types, string subtypes, string powerToughness)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [card], Battlefield: [.. Mana, .. Mine], Graveyard: ["Craw Wurm"]),
            new Seat(Battlefield: Theirs, Graveyard: ["Air Elemental"]));
        var copier = t.Alice.Zones.Hand.GetCards().Single(c => c.Name != "Wastes");
        var asked = Answer(t, chosen);
        CardSnapshotDto? shown = null;

        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(copier),
            () => { if (copier.Zone == ZoneType.Battlefield) shown = Look.At(t, copier); return null; }));

        t.Problems.Should().BeEmpty();
        asked.Should().ContainSingle("it is asked once, as it enters")
            .Which.Should().BeEquivalentTo(offered.Split('|'));
        shown.Should().NotBeNull("it is on the battlefield");
        var copy = t.Facade.Game.Services.Effects.Compute((Permanent)copier);
        copy.Name.Should().Be(name);
        copy.Types.Select(x => x.ToString()).Should().BeEquivalentTo(types.Split('|'));
        if (subtypes.Length > 0)
            copy.Subtypes.Select(x => x.ToString()).Should().Contain(subtypes.Split('|'));
        if (powerToughness.Length > 0)
            $"{shown!.Power}/{shown.Toughness}".Should().Be(powerToughness);
    }

    [Theory]
    [InlineData("Vesuva", "Mountain|Island", "Mountain", "Mountain", "")]
    [InlineData("Echoing Deeps", "Forest|Mountain", "Mountain", "Mountain", "Cave")]
    public async Task ALandThatEntersAsACopy_IsOfferedLands_AndEntersTapped(
        string card, string offered, string chosen, string name, string added)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [card], Battlefield: ["Island", "Grizzly Bears"], Graveyard: ["Forest"]),
            new Seat(Battlefield: ["Mountain"], Graveyard: ["Mountain"]));
        var land = t.In(t.Alice, ZoneType.Hand, card);
        var asked = Answer(t, chosen);

        await t.RunAsync(Look.InMain(t, () => new PlayLandCommand(land.InstanceId), () => null));

        t.Problems.Should().BeEmpty();
        asked.Should().ContainSingle().Which.Should().BeEquivalentTo(offered.Split('|'));
        ((Permanent)land).IsTapped.Should().BeTrue();
        var copy = t.Facade.Game.Services.Effects.Compute((Permanent)land);
        copy.Name.Should().Be(name);
        if (added.Length > 0) copy.Subtypes.Select(x => x.ToString()).Should().Contain(added);
    }

    [Fact]
    public async Task SparkDouble_OfALegendaryCreature_HasItsExtraCounter_AndBothStay()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Spark Double"], Battlefield: [.. Mana, "Kataki, War's Wage"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var kataki = t.In(t.Alice, ZoneType.Battlefield, "Kataki, War's Wage");
        var dbl = t.In(t.Alice, ZoneType.Hand, "Spark Double");
        var asked = Answer(t, "Kataki, War's Wage");
        CardSnapshotDto? shown = null;

        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(dbl),
            () => { shown = Look.At(t, dbl); return null; }));

        t.Problems.Should().BeEmpty();
        asked.Should().ContainSingle().Which.Should().BeEquivalentTo(["Kataki, War's Wage"]);
        kataki.Zone.Should().Be(ZoneType.Battlefield);
        (shown!.Power, shown.Toughness).Should().Be((3, 2));
    }

    [Fact]
    public async Task SparkDouble_OfAPlaneswalker_HasOneMoreLoyaltyCounter()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Spark Double"], Battlefield: [.. Mana, "Jace Beleren"]),
            new Seat());
        var dbl = t.In(t.Alice, ZoneType.Hand, "Spark Double");
        Answer(t, "Jace Beleren");
        int? loyalty = null;
        var zone = ZoneType.Library;

        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(dbl),
            () => { zone = dbl.Zone; loyalty = ((Permanent)dbl).GetEffectiveLoyalty(); return null; }));

        t.Problems.Should().BeEmpty();
        zone.Should().Be(ZoneType.Battlefield);
        loyalty.Should().Be(4, "Jace Beleren's 3, and one more");
    }

    [Fact]
    public async Task ChoosingNothing_LeavesItAsPrinted()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Clone"], Battlefield: Mana),
            new Seat(Battlefield: ["Hill Giant"]));
        var clone = t.In(t.Alice, ZoneType.Hand, "Clone");
        var asked = Answer(t, chosen: null);

        await t.RunAsync(Look.InMain(t, () => LiveTable.Cast(clone), () => null));

        t.Problems.Should().BeEmpty();
        asked.Should().ContainSingle();
        clone.Zone.Should().Be(ZoneType.Graveyard, "a 0/0 creature dies (CR 704.5f)");
    }

    /// <summary>Answers each choice with <paramref name="chosen"/> (null: nothing)
    /// and records the names offered.</summary>
    private static List<List<string>> Answer(LiveTable t, string? chosen)
    {
        var asked = new List<List<string>>();
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            // A double-faced card first asks which face (CR 712.12): the table's plain answer.
            if (options.Any(o => o.Label.StartsWith("Glasspool", StringComparison.Ordinal))) return null;
            asked.Add(options.Select(o => o.Label).ToList());
            return new ChoiceCommand(
                p.ChoiceView!.Kind,
                chosen is null ? [] : [options.First(o => o.Label == chosen).Id]);
        };
        return asked;
    }
}
