using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4432 — characteristic-defining power and toughness during real games:
/// Tarmogoyf as graveyards change, the layers above and around it, tokens that
/// have such an ability, and copies of one.
/// </summary>
public sealed class CharacteristicDefiningScenariosInAGameTests
{
    private static (int, int)? Shown(LiveTable t, ICard card) =>
        CharacteristicDefiningPowerToughnessInAGameTests.Shown(t, card);

    private static ICard Token(LiveTable t, string name) =>
        t.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == name && c is Permanent { IsToken: true });

    /// <summary>The issue's repro: a Kindred instant is two card types (CR 205.2a).</summary>
    [Fact]
    public async Task Tarmogoyf_IsTwoThree_AfterATarfire()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Tarmogoyf", "Tarfire"], Battlefield: ["Forest", "Wastes", "Mountain", "Mountain"],
                Library: ["Wastes", "Wastes"]),
            new Seat());
        var goyf = t.In(t.Alice, ZoneType.Hand, "Tarmogoyf");
        var tarfire = t.In(t.Alice, ZoneType.Hand, "Tarfire");
        var seen = new List<(int, int)?>();

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(goyf),
            () => { seen.Add(Shown(t, goyf)); return LiveTable.Cast(tarfire); },
            () => { seen.Add(Shown(t, goyf)); return null; }));

        seen.Should().Equal((0, 1), (2, 3));
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task Tarmogoyf_CountsCardTypesInBothGraveyards_AsTheGameGoes()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Tarmogoyf", "Lightning Bolt", "Divination"],
                Battlefield: ["Forest", "Forest", "Mountain", "Island", "Wastes", "Wastes", "Wastes"],
                Library: ["Wastes", "Wastes"]),
            new Seat(Graveyard: ["Mountain", "Grizzly Bears"]));
        var goyf = t.In(t.Alice, ZoneType.Hand, "Tarmogoyf");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var divination = t.In(t.Alice, ZoneType.Hand, "Divination");
        var seen = new List<(int, int)?>();

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(goyf),
            () => { seen.Add(Shown(t, goyf)); return LiveTable.Cast(bolt); },
            () => { seen.Add(Shown(t, goyf)); return LiveTable.Cast(divination); },
            () => { seen.Add(Shown(t, goyf)); return null; }));

        goyf.Zone.Should().Be(ZoneType.Battlefield);
        seen.Should().Equal(
            (2, 3),  // land + creature, both in Bob's graveyard
            (3, 4),  // + instant, in Alice's
            (4, 5)); // + sorcery
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task Tarmogoyf_HasItsSize_InTheLibrary_OnTheStack_AndInExile()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Tarmogoyf"], Battlefield: ["Forest", "Wastes"], Library: ["Tarmogoyf", "Tarmogoyf"]),
            new Seat(Graveyard: ["Mountain", "Grizzly Bears", "Lightning Bolt"]));
        var cast = (Creature)t.In(t.Alice, ZoneType.Hand, "Tarmogoyf");
        var inLibrary = (Creature)t.In(t.Alice, ZoneType.Library, "Tarmogoyf");
        var exiled = (Creature)t.Alice.Zones.Library.GetCards().Last(c => c.Name == "Tarmogoyf");
        t.Alice.Zones.Library.RemoveCard(exiled);
        StartingPosition.Put(t.Facade, t.Alice, exiled, ZoneType.Exile);
        (int, int)? onStack = null;
        t.Observe = _ => { if (cast.Zone == ZoneType.Stack) onStack = (cast.Power, cast.Toughness); };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cast)));

        onStack.Should().Be((3, 4));
        (inLibrary.Power, inLibrary.Toughness).Should().Be((3, 4));
        Shown(t, exiled).Should().Be((3, 4));
    }

    [Fact]
    public async Task APumpAndACounter_ApplyOnTopOfTheDefinedSize()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Mutagenic Growth"], Battlefield: ["Tarmogoyf", "Forest"]),
            new Seat(Graveyard: ["Mountain"]));
        var goyf = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Tarmogoyf");
        goyf.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);
        t.PreferTargets.Add(goyf.InstanceId);
        (int, int)? seen = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Mutagenic Growth")),
            () => { seen = Shown(t, goyf); return null; }));

        // Defined 1/2 (a land; the Growth itself is in the graveyard after: +instant) = 2/3,
        // then +2/+2 and a +1/+1 counter (CR 613.4a, 613.4c).
        seen.Should().Be((5, 6));
    }

    [Fact]
    public async Task LosingAllAbilities_RemovesTheDefinition()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Merfolk Trickster"], Battlefield: ["Island", "Island"]),
            new Seat(Battlefield: ["Tarmogoyf"], Graveyard: ["Mountain", "Grizzly Bears"]));
        var goyf = t.In(t.Bob, ZoneType.Battlefield, "Tarmogoyf");
        t.PreferTargets.Add(goyf.InstanceId);
        var seen = new List<(int, int)?>();

        await t.RunAsync(t.InMain(
            () => { seen.Add(Shown(t, goyf)); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Merfolk Trickster")); },
            () => { seen.Add(Shown(t, goyf)); return null; }));

        // CR 613.1f / 613.4a: abilities go in layer 6, before layer 7a reads them,
        // leaving the printed */1+* as 0/1.
        seen.Should().Equal((2, 3), (0, 1));
    }

    [Fact]
    public async Task ACopyToken_HasTheCopiedAbility()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cackling Counterpart"], Battlefield: ["Tarmogoyf", "Island", "Island", "Wastes"]),
            new Seat(Graveyard: ["Mountain", "Grizzly Bears"]));
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Tarmogoyf").InstanceId);
        (int, int)? seen = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")),
            () => { seen = Shown(t, Token(t, "Tarmogoyf")); return null; }));

        seen.Should().Be((3, 4), "CR 707.2 — land, creature and the Counterpart's instant");
    }

    [Fact]
    public async Task BloodMoon_ChangesWhatDomainCounts()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon"], Battlefield: ["Nishoba Brawler", "Steam Vents", "Forest", "Mountain", "Wastes", "Wastes"]),
            new Seat());
        var brawler = t.In(t.Alice, ZoneType.Battlefield, "Nishoba Brawler");
        var seen = new List<(int, int)?>();

        await t.RunAsync(t.InMain(
            () => { seen.Add(Shown(t, brawler)); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Blood Moon")); },
            () => { seen.Add(Shown(t, brawler)); return null; }));

        seen.Should().Equal((3, 3), (2, 3)); // CR 305.7: Steam Vents is only a Mountain
    }

    [Fact]
    public async Task WrennAndSeven_Treefolk_IsAsBigAsYourLands()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Wrenn and Seven", "Forest", "Forest", "Wastes"]), new Seat());
        var wrenn = t.In(t.Alice, ZoneType.Battlefield, "Wrenn and Seven");
        var minusThree = wrenn.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -3);
        (int, int)? seen = null;

        await t.RunAsync(t.InMain(
            () => new ActivateLoyaltyAbilityCommand(wrenn.InstanceId, minusThree.Id),
            () => { seen = Shown(t, Token(t, "Treefolk")); return null; }));

        seen.Should().Be((3, 3));
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task BonnyPall_Beau_IsAsBigAsYourLands()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bonny Pall, Clearcutter"], Battlefield: ["Forest", "Island", "Island", "Wastes", "Wastes", "Wastes"]),
            new Seat());
        (int, int)? seen = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Bonny Pall, Clearcutter")),
            () => { seen = Shown(t, Token(t, "Beau")); return null; }));

        seen.Should().Be((6, 6));
    }

    [Fact]
    public async Task VoiceOfResurgence_Elemental_IsAsBigAsYourCreatureCount_AndFollowsIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Memnite"], Battlefield: ["Voice of Resurgence", "Grizzly Bears", "Mountain"]),
            new Seat());
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Voice of Resurgence").InstanceId);
        var seen = new List<(int, int)?>();

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt")),
            () => { seen.Add(Shown(t, Token(t, "Elemental"))); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Memnite")); },
            () => { seen.Add(Shown(t, Token(t, "Elemental"))); return null; }));

        seen.Should().Equal((2, 2), (3, 3));
    }

    [Fact]
    public async Task Svogthos_Animated_IsAsBigAsTheCreatureCardsInYourGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Svogthos, the Restless Tomb", "Swamp", "Forest", "Wastes", "Wastes", "Wastes"],
                Graveyard: ["Grizzly Bears", "Memnite"]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var svogthos = t.In(t.Alice, ZoneType.Battlefield, "Svogthos, the Restless Tomb");
        var animate = svogthos.Abilities.OfType<ActivatedAbility>().Single();
        (int, int)? seen = null;

        await t.RunAsync(t.InMain(
            () => new ActivateAbilityCommand(svogthos.InstanceId, animate.Id),
            () => { seen = Shown(t, svogthos); return null; }));

        seen.Should().Be((2, 2), "your graveyard only");
    }

    [Fact]
    public async Task KarnScionOfUrza_Construct_GrowsWithYourArtifacts()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Memnite"], Battlefield: ["Karn, Scion of Urza", "Mishra's Bauble"]), new Seat());
        var karn = t.In(t.Alice, ZoneType.Battlefield, "Karn, Scion of Urza");
        var minusTwo = karn.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2);
        var seen = new List<(int, int)?>();

        await t.RunAsync(t.InMain(
            () => new ActivateLoyaltyAbilityCommand(karn.InstanceId, minusTwo.Id),
            () => { seen.Add(Shown(t, Token(t, "Construct"))); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Memnite")); },
            () => { seen.Add(Shown(t, Token(t, "Construct"))); return null; }));

        seen.Should().Equal((2, 2), (3, 3));
    }

    [Fact]
    public async Task MasterOfEtherium_PumpsYourOtherArtifactCreatures()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Memnite", "Island", "Wastes", "Wastes"], Hand: ["Master of Etherium"]), new Seat());
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var master = t.In(t.Alice, ZoneType.Hand, "Master of Etherium");
        var seen = new List<(int, int)?>();

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(master),
            () => { seen.Add(Shown(t, memnite)); seen.Add(Shown(t, master)); return null; }));

        seen.Should().Equal((2, 2), (2, 2));
    }
}
