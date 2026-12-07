using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4455 — CR 106.6, 601.2h: which floating mana a payment spends. Mana whose
/// effect applies to the spell goes first, then mana with no effect, and mana
/// whose effect does nothing for what is paid for goes last.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class RiderManaUnitSelectionInAGameTests
{
    private static List<ICard> Named(LiveTable t, ZoneType zone, string name) =>
        t.Alice.Zones.GetZone(zone).GetCards().Where(c => c.Name == name).ToList();

    private static bool HasHaste(ICard creature) => ((Creature)creature).HasEffectiveKeyword("Haste");

    /// <summary>
    /// Arena of Glory's "{R}, {T}, Exert: Add {R}{R}". No command reaches it
    /// (#4461: ActivateManaAbilityCommand names a colour, and the land's plain
    /// {R} ability is first), so it is activated as the engine does.
    /// </summary>
    private static void Exert(LiveTable t)
    {
        var arena = t.In(t.Alice, ZoneType.Battlefield, "Arena of Glory");
        var exert = arena.Abilities.OfType<ManaAbility>().Single(a => a.ProvenanceReaction is not null);
        new ManaAbilityActivator(t.Facade.EventBus).ActivateManaAbility(exert, t.Alice);
    }

    private static Func<GameCommand?> Tap(ICard land, string color) =>
        () => new ActivateManaAbilityCommand(land.InstanceId, color);

    [Fact]
    public async Task ArenaExertMana_StaysFloatingForTheCreatures_WhenAnInstantCanTakeThePlainRed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Grim Lavamancer", "Grim Lavamancer"],
                Battlefield: ["Arena of Glory", "Mountain", "Mountain"]),
            new Seat());
        var mountains = Named(t, ZoneType.Battlefield, "Mountain");
        var creatures = Named(t, ZoneType.Hand, "Grim Lavamancer");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var haste = new List<bool>();

        await t.RunAsync(t.InMain(
            Tap(mountains[0], "R"),
            () => { Exert(t); return new ActivateManaAbilityCommand(mountains[1].InstanceId, "R"); },
            () => LiveTable.Cast(bolt),
            () => LiveTable.Cast(creatures[0]),
            () => LiveTable.Cast(creatures[1]),
            () => { haste.AddRange(creatures.Select(HasHaste)); return null; }));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(17);
        haste.Should().Equal([true, true], "the Bolt took the Mountain's {R}, so each creature was paid with exert mana");
    }

    [Fact]
    public async Task ArenaExertMana_PaysACreatureSpell_WhichGainsHaste()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grim Lavamancer"], Battlefield: ["Arena of Glory", "Mountain", "Mountain"]),
            new Seat());
        var mountains = Named(t, ZoneType.Battlefield, "Mountain");
        var creature = t.In(t.Alice, ZoneType.Hand, "Grim Lavamancer");
        bool? haste = null;

        await t.RunAsync(t.InMain(
            Tap(mountains[0], "R"),
            () => { Exert(t); return new ActivateManaAbilityCommand(mountains[1].InstanceId, "R"); },
            () => LiveTable.Cast(creature),
            () => { haste = HasHaste(creature); return null; }));

        t.Problems.Should().BeEmpty();
        haste.Should().BeTrue("CR 106.6: the exert mana is spent on the creature spell before the plain {R}");
    }

    [Fact]
    public async Task ArenaExertMana_DoesNotPayAGenericPip_ThatAnotherColourCanPay()
    {
        // Lightning Strike {1}{R}: only exert mana pays the {R}; the Forest's {G} pays the {1}.
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Strike", "Grim Lavamancer"], Battlefield: ["Arena of Glory", "Mountain", "Forest"]),
            new Seat());
        var mountain = t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        var forest = t.In(t.Alice, ZoneType.Battlefield, "Forest");
        var strike = t.In(t.Alice, ZoneType.Hand, "Lightning Strike");
        var creature = t.In(t.Alice, ZoneType.Hand, "Grim Lavamancer");
        bool? haste = null;

        await t.RunAsync(t.InMain(
            Tap(mountain, "R"),
            () => { Exert(t); return new ActivateManaAbilityCommand(forest.InstanceId, "G"); },
            () => LiveTable.Cast(strike),
            () => LiveTable.Cast(creature),
            () => { if (creature.Zone == ZoneType.Battlefield) haste = HasHaste(creature); return null; }));

        t.Problems.Should().BeEmpty();
        haste.Should().BeTrue("one exert {R} is still floating for the creature");
    }

    [Fact]
    public async Task ArenaExertMana_DoesNotPayAnAbility_ThatAPlainRedCanPay()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grim Lavamancer", "Grim Lavamancer"],
                Battlefield: ["Arena of Glory", "Mountain", "Mountain", "Blazing Rootwalla"]),
            new Seat());
        var mountains = Named(t, ZoneType.Battlefield, "Mountain");
        var creatures = Named(t, ZoneType.Hand, "Grim Lavamancer");
        var rootwalla = t.In(t.Alice, ZoneType.Battlefield, "Blazing Rootwalla");
        var pump = rootwalla.Abilities.OfType<ActivatedAbility>().Single();
        var haste = new List<bool>();

        await t.RunAsync(t.InMain(
            Tap(mountains[0], "R"),
            () => { Exert(t); return new ActivateManaAbilityCommand(mountains[1].InstanceId, "R"); },
            () => new ActivateAbilityCommand(rootwalla.InstanceId, pump.Id),
            () => LiveTable.Cast(creatures[0]),
            () => LiveTable.Cast(creatures[1]),
            () => { haste.AddRange(creatures.Select(HasHaste)); return null; }));

        t.Problems.Should().BeEmpty();
        haste.Should().Equal([true, true], "the pump took the Mountain's {R}");
    }

    /// <summary>Warping Wail's "create a 1/1 Eldrazi Scion" mode.</summary>
    private const int ScionMode = 2;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BoseijuMana_IsNotSpentOnACreature_WhenOtherManaIsFloating(bool boseijuFirst)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Signal Pest", "Warping Wail"], Battlefield: ["Boseiju, Who Shelters All", "Wastes", "Wastes"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var boseiju = t.In(t.Alice, ZoneType.Battlefield, "Boseiju, Who Shelters All");
        var wastes = Named(t, ZoneType.Battlefield, "Wastes");
        var pest = t.In(t.Alice, ZoneType.Hand, "Signal Pest");
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        var counterspell = t.In(t.Bob, ZoneType.Hand, "Counterspell");
        t.ModeAnswer = ScionMode;
        ICard[] order = boseijuFirst ? [boseiju, wastes[0], wastes[1]] : [wastes[0], wastes[1], boseiju];

        await t.RunAsync(
            t.InMain(Tap(order[0], "C"), Tap(order[1], "C"), Tap(order[2], "C"),
                () => LiveTable.Cast(pest), () => LiveTable.Cast(wail)),
            _ => t.AliceTurn && t.StackCount == 1 && wail.Zone == ZoneType.Stack && counterspell.Zone == ZoneType.Hand
                ? LiveTable.Cast(counterspell) : null);

        t.Problems.Should().BeEmpty();
        pest.Zone.Should().Be(ZoneType.Battlefield);
        counterspell.Zone.Should().Be(ZoneType.Graveyard, "Bob cast it");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name.Contains("Scion"),
            "CR 101.2, 106.6: Boseiju's {C} stayed for the instant, which can't be countered");
    }

    [Fact]
    public async Task CavernMana_IsSpentOnAMatchingCreature_BeforeAPlainManaOfTheSameColour()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cavern of Souls", "Goblin Guide"], Battlefield: ["Mountain"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        var guide = t.In(t.Alice, ZoneType.Hand, "Goblin Guide");
        var mountain = t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        var counterspell = t.In(t.Bob, ZoneType.Hand, "Counterspell");
        t.ChoiceAnswer = p =>
        {
            var goblin = p.ChoiceOptions?.FirstOrDefault(o => o.Label == "Goblin");
            return goblin is null ? null : new ChoiceCommand(p.ChoiceView!.Kind, [goblin.Id]);
        };

        await t.RunAsync(
            t.InMain(() => new PlayLandCommand(cavern.InstanceId), Tap(mountain, "R"),
                () => new ActivateManaAbilityCommand(cavern.InstanceId, "R"), () => LiveTable.Cast(guide)),
            _ => t.AliceTurn && t.StackCount == 1 && counterspell.Zone == ZoneType.Hand ? LiveTable.Cast(counterspell) : null);

        t.Problems.Should().BeEmpty();
        counterspell.Zone.Should().Be(ZoneType.Graveyard, "Bob cast it");
        guide.Zone.Should().Be(ZoneType.Battlefield, "CR 106.6: Cavern's {R} paid, so the spell can't be countered");
    }
}
