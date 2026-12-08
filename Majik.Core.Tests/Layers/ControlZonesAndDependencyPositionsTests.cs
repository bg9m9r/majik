using System.Collections.Immutable;
using FluentAssertions;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using static Majik.Core.Tests.Layers.LayerBoard;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4584 — the positions of <c>Cr613ControlAndZonesInAGameTests</c> and
/// <c>Cr613DependencyInAGameTests</c>, as data.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class ControlZonesAndDependencyPositionsTests
{
    private static ObjectCharacteristics HonorOfThePure => Permanent("Honor of the Pure", CardType.Enchantment)
        .WithAbilities(Static(Selector.Permanents(CreaturesYouControl & ObjectFilter.Is(ManaColor.White)), Gets(1, 1)));

    /// <summary>Alice takes Bob's white creature: control is layer 2, so Alice's Honor of the
    /// Pure (layer 7c) now applies to it, and it gains haste in layer 6.</summary>
    [Fact]
    public void Rule613_1b_AStolenCreature_GetsItsNewControllersAnthem_AndTheGrantedHaste()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, HonorOfThePure);
        var champion = b.Add(b.Bob, Creature("Champion of the Parish", 1, 1, CardSubtype.Human) with { Colors = [ManaColor.White] });
        b.Compute()[champion].PowerToughness().Should().Be((1, 1));

        b.ResolveOn(b.Alice, champion, new LayerPart.Control(PlayerSelector.You), Has("Haste"));

        var view = b.Compute();
        view[champion].Controller.Should().Be(b.Alice);
        view[champion].PowerToughness().Should().Be((2, 2));
        view[champion].Keywords.Should().Contain("Haste");
    }

    /// <summary>Changeling is a characteristic-defining ability (CR 702.73a), applied first in
    /// layer 4 (CR 613.3), so the creature is the type Plague Engineer's controller chose.</summary>
    [Fact]
    public void Rule702_73_AChangeling_IsTheTypePlagueEngineerChose()
    {
        var everyType = new AbilityDef.Static(
            ContinuousEffectDef.Of(Selector.Source, new LayerPart.Type(TypeChange.Add(subtypes: [CardSubtype.Merfolk, CardSubtype.Goblin, CardSubtype.Bear]))),
            characteristicDefining: true);
        var b = new LayerBoard();
        // The Engineer is older than the changeling: timestamp order would not help.
        b.Add(b.Bob, Creature("Plague Engineer", 2, 2, CardSubtype.Phyrexian).WithAbilities(
            Static(Selector.Permanents(ObjectFilter.Is(CardType.Creature) & ObjectFilter.Is(CardSubtype.Merfolk) & ObjectFilter.OpponentControls),
                Gets(-1, -1))));
        var changeling = b.Add(b.Alice, Creature("Universal Automaton", 1, 1, CardSubtype.Shapeshifter).WithAbilities(Keyword("Changeling"), everyType));

        b.Compute()[changeling].PowerToughness().Should().Be((0, 0));
    }

    /// <summary>Graveyards hold an instant, a land, a Kindred instant and a creature: four card
    /// types. Every Tarmogoyf, in any zone, is 4/5 (CR 604.3).</summary>
    [Theory]
    [InlineData(ZoneType.Battlefield)]
    [InlineData(ZoneType.Hand)]
    [InlineData(ZoneType.Graveyard)]
    [InlineData(ZoneType.Library)]
    [InlineData(ZoneType.Exile)]
    public void Rule604_3_TarmogoyfHasItsPowerAndToughness_InEveryZone(ZoneType zone)
    {
        var b = new LayerBoard();
        b.Add(b.Alice, Permanent("Lightning Bolt", CardType.Instant), ZoneType.Graveyard);
        b.Add(b.Alice, Basic(CardSubtype.Forest), ZoneType.Graveyard);
        b.Add(b.Bob, Permanent("Crib Swap", CardType.Kindred, CardType.Instant), ZoneType.Graveyard);
        b.Add(b.Bob, GrizzlyBears, ZoneType.Graveyard);
        var goyf = b.Add(b.Alice, Tarmogoyf, zone);

        b.Compute()[goyf].PowerToughness().Should().Be((4, 5));
    }

    /// <summary>Grist: "As long as Grist isn't on the battlefield, it's a 1/1 Insect creature in
    /// addition to its other types" (CR 113.6b: the ability says where it functions).</summary>
    [Theory]
    [InlineData(ZoneType.Hand, true)]
    [InlineData(ZoneType.Graveyard, true)]
    [InlineData(ZoneType.Battlefield, false)]
    public void Rule113_6b_GristIsA1x1InsectCreature_OffTheBattlefield(ZoneType zone, bool creature)
    {
        var offBattlefield = Enum.GetValues<ZoneType>().Where(z => z != ZoneType.Battlefield).ToImmutableHashSet();
        var b = new LayerBoard();
        var grist = b.Add(b.Alice,
            (Permanent("Grist, the Hunger Tide", CardType.Planeswalker) with { Supertypes = [CardSupertype.Legendary] })
            .WithAbilities(new AbilityDef.Static(ContinuousEffectDef.Of(Selector.Source, IsAlso(CardType.Creature, CardSubtype.Insect), BaseIs(1, 1)))
            {
                FunctionsIn = offBattlefield,
            }),
            zone);

        var view = b.Compute();

        view[grist].Is(CardType.Creature).Should().Be(creature);
        view[grist].PowerToughness().Should().Be(creature ? (1, 1) : null);
        view[grist].Is(CardType.Planeswalker).Should().BeTrue();
    }

    /// <summary>An object no effect applies to has its starting values: an MDFC played as its
    /// back face has only the back face's characteristics (CR 712.8), which the board gives.</summary>
    [Fact]
    public void Rule712_8_AnObjectUnderNoEffect_HasItsStartingCharacteristics()
    {
        var b = new LayerBoard();
        var back = Land("Hengegate Pathway") with { Colors = [] };
        var pathway = b.Add(b.Alice, back);

        b.Compute()[pathway].Should().BeSameAs(b.State.Find(pathway)!.Printed);
    }

    /// <summary>An uncrewed Vehicle is an artifact with no power or toughness (CR 301.7,
    /// 208.3); crewed, it is an artifact creature with its printed ones (CR 301.7b).</summary>
    [Fact]
    public void Rule301_7_AVehicleIsACreatureOnlyWhileCrewed()
    {
        var b = new LayerBoard();
        var copter = b.Add(b.Alice,
            Permanent("Smuggler's Copter", CardType.Artifact) with { Subtypes = [CardSubtype.Vehicle], Power = 3, Toughness = 3 });

        var uncrewed = b.Compute()[copter];
        uncrewed.Is(CardType.Creature).Should().BeFalse();
        uncrewed.PowerToughness().Should().BeNull();

        b.ResolveOn(b.Alice, copter, IsAlso(CardType.Creature));

        var crewed = b.Compute()[copter];
        crewed.Types.Should().BeEquivalentTo([CardType.Artifact, CardType.Creature]);
        crewed.PowerToughness().Should().Be((3, 3));
    }

    // ---- Family 1: a type-changing effect before "all creatures" ----

    /// <summary>Anthem of Champions asks which permanents are creatures after layer 4:
    /// Mutavault animated afterwards gets +1/+1.</summary>
    [Fact]
    public void Rule613_1d_AnAnthemOlderThanAnAnimation_ReachesTheAnimatedLand()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, AnthemOfChampions);
        var vault = b.Add(b.Alice, Mutavault);
        b.AnimateMutavault(b.Alice, vault);

        var view = b.Compute();

        view[vault].Is(CardType.Creature).Should().BeTrue();
        view[vault].PowerToughness().Should().Be((3, 3), "layer 4 comes before 7c (CR 613.1)");
    }

    /// <summary>The same for a layer 6 "creatures you control have trample".</summary>
    [Fact]
    public void Rule613_1d_AKeywordGrantToCreatures_ReachesTheAnimatedLand()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, GarruksUprising);
        var vault = b.Add(b.Alice, Mutavault);
        b.Compute()[vault].Keywords.Should().BeEmpty();

        b.AnimateMutavault(b.Alice, vault);

        b.Compute()[vault].Keywords.Should().Contain("Trample", "layer 4 comes before layer 6 (CR 613.1)");
    }

    /// <summary>A resolved "creatures you control get +2/+0" has its set fixed as it resolved
    /// (CR 611.2c): the animated land in it keeps the bonus, and it is not read again.</summary>
    [Fact]
    public void Rule611_2c_APumpOfCreaturesYouControl_IncludesAnAnimatedLand()
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Alice, Mutavault);
        b.AnimateMutavault(b.Alice, vault);
        b.Resolve(b.Alice, vault, [vault], Gets(2, 0));

        b.Compute()[vault].PowerToughness().Should().Be((4, 2));
    }

    // ---- Family 2: an ability-removing effect before an effect that reads abilities ----

    /// <summary>Lord of Atlantis is older than the removal that hits the Lord itself, but its
    /// layer 6 grant depends on the removal (CR 613.8a), so the removal applies first and the
    /// Lord's effect never starts: no islandwalk and no +1/+1.</summary>
    [Fact]
    public void Rule613_8a_ALordThatLosesItsAbilities_NeverStartsItsEffect()
    {
        var b = new LayerBoard();
        var lord = b.Add(b.Alice, LordOfAtlantis);
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        b.Compute()[drowner].Keywords.Should().Contain("Islandwalk");
        b.Compute()[drowner].PowerToughness().Should().Be((3, 2));

        b.Trickster(b.Bob, lord);

        var view = b.Compute();
        view[lord].Abilities.Should().BeEmpty();
        ExpectedFailure.Because(LayerEngineIssues.Dependency, () =>
        {
            view[drowner].Keywords.Should().BeEquivalentTo(["Flash", "Vigilance"], "only the Drowner's own abilities (CR 613.8a)");
            view[drowner].PowerToughness().Should().Be((2, 1));
        });
    }

    /// <summary>Empyrean Eagle reads flying after layer 6: an Ornithopter that loses all
    /// abilities gets nothing.</summary>
    [Fact]
    public void Rule613_1f_ACreatureThatLosesFlying_LosesTheBonusForFlyers()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, EmpyreanEagle);
        var thopter = b.Add(b.Alice, Ornithopter);
        b.Compute()[thopter].PowerToughness().Should().Be((1, 3));

        b.Trickster(b.Bob, thopter);

        var view = b.Compute();
        view[thopter].Keywords.Should().BeEmpty();
        view[thopter].PowerToughness().Should().Be((0, 2), "layer 6 comes before 7c (CR 613.1)");
    }

    /// <summary>The adding side: Inkmoth Nexus gets flying from its animation (layer 6), so the
    /// Eagle gives it +1/+1.</summary>
    [Fact]
    public void Rule613_1f_ACreatureThatGainsFlying_GetsTheBonusForFlyers()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, EmpyreanEagle);
        var inkmoth = b.Add(b.Alice, InkmothNexus);
        b.AnimateInkmoth(b.Alice, inkmoth);

        b.Compute()[inkmoth].PowerToughness().Should().Be((2, 2), "layer 6 comes before 7c (CR 613.1)");
    }

    // ---- Family 3: a control-changing effect before "you control" ----

    /// <summary>Alice takes Bob's Anthem of Champions: layer 2 is first, so "creatures you
    /// control" is now Alice's creatures.</summary>
    [Fact]
    public void Rule613_1b_AStolenAnthem_BoostsItsNewControllersCreatures()
    {
        var b = new LayerBoard();
        var anthem = b.Add(b.Bob, AnthemOfChampions);
        var mine = b.Add(b.Alice, GrizzlyBears);
        var theirs = b.Add(b.Bob, GrizzlyBears);
        (b.Compute()[mine].Power, b.Compute()[theirs].Power).Should().Be((2, 3));

        b.ResolveOn(b.Alice, anthem, new LayerPart.Control(PlayerSelector.You));

        var view = b.Compute();
        view[mine].PowerToughness().Should().Be((3, 3), "Alice controls the Anthem (CR 613.1b)");
        view[theirs].PowerToughness().Should().Be((2, 2));
    }

    /// <summary>The same into layer 6: Garruk's Uprising's trample moves with it.</summary>
    [Fact]
    public void Rule613_1b_AStolenKeywordGrant_MovesToItsNewControllersCreatures()
    {
        var b = new LayerBoard();
        var uprising = b.Add(b.Bob, GarruksUprising);
        var mine = b.Add(b.Alice, GrizzlyBears);
        var theirs = b.Add(b.Bob, GrizzlyBears);
        b.ResolveOn(b.Alice, uprising, new LayerPart.Control(PlayerSelector.You));

        var view = b.Compute();

        view[mine].Keywords.Should().Contain("Trample");
        view[theirs].Keywords.Should().BeEmpty();
    }

    /// <summary>The same into layer 4: Alice takes Bob's Dryad of the Ilysian Grove, so her
    /// Mutavault is every basic land type and Bob's is none.</summary>
    [Fact]
    public void Rule613_1b_AStolenDryad_ChangesItsNewControllersLands()
    {
        var b = new LayerBoard();
        var dryad = b.Add(b.Bob, DryadOfTheIlysianGrove);
        var mine = b.Add(b.Alice, Mutavault);
        var theirs = b.Add(b.Bob, Mutavault);
        b.ResolveOn(b.Alice, dryad, new LayerPart.Control(PlayerSelector.You));

        var view = b.Compute();

        view[mine].Subtypes.Should().BeEquivalentTo(FiveBasicTypes, "layer 2 comes before 4 (CR 613.1b)");
        view[theirs].Subtypes.Should().BeEmpty();
        view[mine].Abilities.Select(a => a.Def).OfType<AbilityDef.BasicLandMana>().Select(m => m.LandType)
            .Should().BeEquivalentTo(FiveBasicTypes, "each basic land type brings its mana ability (CR 305.6)");
    }
}
