using FluentAssertions;
using Majik.Core.Zones;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.TestSupport;
using Xunit;
using static Majik.Core.Tests.Layers.LayerBoard;

namespace Majik.Core.Tests.Layers;

/// <summary>Issues the data-only positions wait for.</summary>
internal static class LayerEngineIssues
{
    /// <summary>Structural step 6.4: dependency by trial application (CR 613.8). Until it lands
    /// <see cref="LayerEngine"/> orders a sublayer by timestamp only.</summary>
    public const int Dependency = 4586;
}

/// <summary>
/// #4584 — the layer 6 positions of the CR 613 matrix
/// (<c>Majik.Core.Api.Tests/LayerMatrix/Cr613AbilityLayerInAGameTests</c>), as
/// data: the same boards given to <see cref="LayerEngine.Compute"/> with no game.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class AbilityLayerPositionsTests
{
    /// <summary>Dress Down is older than the lord: the lord has no ability when layer 6
    /// reaches it, so it makes no layer 6 or 7c effect; the Merfolk loses vigilance too.</summary>
    [Fact]
    public void Rule613_1f_DressDown_ALordLosesItsAnthem_AndTheMerfolkLosesItsKeywords()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, DressDown);
        var lord = b.Add(b.Alice, LordOfAtlantis);
        var drowner = b.Add(b.Alice, FloodpitsDrowner);

        var view = b.Compute();

        view[drowner].Keywords.Should().BeEmpty();
        view[drowner].PowerToughness().Should().Be((2, 1));
        view[lord].Abilities.Should().BeEmpty();
    }

    /// <summary>The same with the lord older than Dress Down. The lord's grant depends on
    /// Dress Down's removal (CR 613.8a), so the removal still applies first and the lord's
    /// effect never starts. Timestamp order alone starts it in layer 6, and CR 613.6 then
    /// carries it into 7c.</summary>
    [Fact]
    public void Rule613_8a_DressDownNewerThanTheLord_TheLordStillMakesNoEffect()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, LordOfAtlantis);
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        b.Add(b.Alice, DressDown);

        var view = b.Compute();

        view[drowner].Keywords.Should().BeEmpty("Dress Down is the later layer 6 effect either way");
        ExpectedFailure.Because(LayerEngineIssues.Dependency, () =>
            view[drowner].PowerToughness().Should().Be((2, 1), "the lord's effect never starts (CR 613.8a)"));
    }

    /// <summary>Tarmogoyf's P/T is a characteristic-defining ability (CR 604.3); losing it in
    /// layer 6 leaves nothing for layer 7a, so it is its printed */1+*: 0/1.</summary>
    [Fact]
    public void Rule604_3_DressDown_TarmogoyfLosesItsCda_AndIs0x1()
    {
        var b = new LayerBoard();
        var goyf = b.Add(b.Alice, Tarmogoyf);
        b.Add(b.Alice, GrizzlyBears, ZoneType.Graveyard);
        b.Compute()[goyf].PowerToughness().Should().Be((1, 2), "one card type in the graveyards");

        b.Add(b.Bob, DressDown);

        b.Compute()[goyf].PowerToughness().Should().Be((0, 1));
    }

    /// <summary>Death's Shadow's "gets -X/-X" is a static ability (layer 7c), not a CDA; under
    /// Dress Down it is lost and the Shadow is a 13/13.</summary>
    [Fact]
    public void Rule613_1f_DeathsShadowUnderDressDown_IsA13x13()
    {
        var b = new LayerBoard();
        b.SetLife(b.Alice, 9);
        var shadow = b.Add(b.Alice, Creature("Death's Shadow", 13, 13, CardSubtype.Avatar).WithAbilities(
            Static(Selector.Source, new LayerPart.PtModify(new PtFormula(-Quantity.YourLife, -Quantity.YourLife)))));
        b.Compute()[shadow].PowerToughness().Should().Be((4, 4));

        b.Add(b.Bob, DressDown);

        b.Compute()[shadow].PowerToughness().Should().Be((13, 13));
    }

    /// <summary>+1/+1 counters are not abilities: under Dress Down they still apply in 7c (CR 613.4c).</summary>
    [Fact]
    public void Rule613_4c_DressDown_CountersStillApply()
    {
        var b = new LayerBoard();
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        b.PutCounters(drowner, CounterType.PlusOnePlusOne, 2);
        b.Add(b.Bob, DressDown);

        var view = b.Compute();

        view[drowner].Keywords.Should().BeEmpty();
        view[drowner].PowerToughness().Should().Be((4, 3));
    }

    /// <summary>Inkmoth Nexus animated first: Dress Down is later in layer 6 and removes the
    /// flying and infect the animation gave it (CR 613.7). An animated land is a creature for
    /// "creatures lose all abilities": the set is read after layer 4.</summary>
    [Fact]
    public void Rule613_7_InkmothAnimatedBeforeDressDown_LosesFlyingAndInfect()
    {
        var b = new LayerBoard();
        var inkmoth = b.Add(b.Alice, InkmothNexus);
        b.AnimateInkmoth(b.Alice, inkmoth);
        b.Add(b.Bob, DressDown);

        var view = b.Compute();

        view[inkmoth].Types.Should().BeEquivalentTo([CardType.Land, CardType.Artifact, CardType.Creature]);
        view[inkmoth].Keywords.Should().BeEmpty();
        view[inkmoth].PowerToughness().Should().Be((1, 1));
    }

    /// <summary>Inkmoth animated after Dress Down keeps what the animation grants (Dress Down
    /// ruling), and loses the abilities it had before.</summary>
    [Fact]
    public void Rule613_7_InkmothAnimatedAfterDressDown_KeepsFlyingAndInfect()
    {
        var b = new LayerBoard();
        var inkmoth = b.Add(b.Alice, InkmothNexus);
        b.Add(b.Bob, DressDown);
        b.AnimateInkmoth(b.Alice, inkmoth);

        var view = b.Compute();

        view[inkmoth].Keywords.Should().BeEquivalentTo(["Flying", "Infect"]);
        view[inkmoth].Abilities.Should().OnlyContain(a => a.IsGranted, "its own activated ability went with Dress Down");
    }

    /// <summary>Zealous Conscripts' trigger resolved and made a control effect. The Conscripts
    /// then lose all abilities; that does not end an effect a resolved ability created
    /// (CR 611.2a, 613.6).</summary>
    [Fact]
    public void Rule613_6_ControlFromAResolvedTrigger_OutlastsItsSourceLosingItsAbilities()
    {
        var b = new LayerBoard();
        var conscripts = b.Add(b.Alice, Creature("Zealous Conscripts", 3, 3, CardSubtype.Human).WithAbilities(Keyword("Haste")));
        var bears = b.Add(b.Bob, GrizzlyBears);
        b.Resolve(b.Alice, conscripts, [bears], new LayerPart.Control(PlayerSelector.You), Has("Haste"));
        b.Trickster(b.Bob, conscripts);

        var view = b.Compute();

        view[conscripts].Abilities.Should().BeEmpty();
        view[bears].Controller.Should().Be(b.Alice);
        view[bears].Keywords.Should().Contain("Haste");
    }

    /// <summary>A token Kiki-Jiki made is a copy: those are its copiable values (CR 707.2), not
    /// an effect of Kiki-Jiki's ability, so Kiki-Jiki losing all abilities changes nothing.</summary>
    [Fact]
    public void Rule613_6_KikiJikisTokenStaysACopy_WhenKikiLosesItsAbilities()
    {
        var b = new LayerBoard();
        var kiki = b.Add(b.Alice, Creature("Kiki-Jiki, Mirror Breaker", 2, 2, CardSubtype.Goblin).WithAbilities(Keyword("Haste")));
        var token = b.Add(b.Alice, GrizzlyBears.WithAbilities(Keyword("Haste")));
        b.Trickster(b.Bob, kiki);

        var view = b.Compute();

        view[token].Name.Should().Be("Grizzly Bears");
        view[token].Keywords.Should().Contain("Haste");
    }

    /// <summary>Animated Inkmoth Nexus that loses all abilities afterwards: no flying, no infect.</summary>
    [Fact]
    public void Rule613_1f_AnAnimatedLandThatLosesAllAbilities_HasNoFlyingOrInfect()
    {
        var b = new LayerBoard();
        var inkmoth = b.Add(b.Alice, InkmothNexus);
        b.AnimateInkmoth(b.Alice, inkmoth);
        b.Trickster(b.Bob, inkmoth);

        var view = b.Compute();

        view[inkmoth].Abilities.Should().BeEmpty();
        view[inkmoth].Is(CardType.Creature).Should().BeTrue();
    }

    /// <summary>Kataki: "Each artifact has 'At the beginning of your upkeep, sacrifice this
    /// artifact unless you pay {1}.'" The view gives every artifact that ability, as an
    /// ability like any other (CR 113.6); making it fire is structural step 9.1.</summary>
    [Fact]
    public void Rule613_1f_KatakiGivesEveryArtifactItsUpkeepAbility()
    {
        var upkeep = new AbilityDef.Other("At the beginning of your upkeep, sacrifice this artifact unless you pay {1}.");
        var b = new LayerBoard();
        b.Add(b.Bob, Creature("Kataki, War's Wage", 2, 1, CardSubtype.Spirit).WithAbilities(
            Static(Selector.Permanents(ObjectFilter.Is(CardType.Artifact)), new LayerPart.Abilities(AbilityChange.Add(upkeep)))));
        var oven = b.Add(b.Alice, Permanent("Witch's Oven", CardType.Artifact));
        var bears = b.Add(b.Alice, GrizzlyBears);

        var view = b.Compute();

        view[oven].Abilities.Should().ContainSingle(a => a.Def.Equals(upkeep) && a.IsGranted);
        view[bears].Abilities.Should().BeEmpty();
    }

    /// <summary>Shadowspear's "equipped creature gets +1/+1 and has trample and lifelink".</summary>
    [Fact]
    public void Rule613_1f_EquipmentGrantsItsKeywords()
    {
        var b = new LayerBoard();
        var bears = b.Add(b.Alice, GrizzlyBears);
        var spear = b.Add(b.Alice, Shadowspear);
        b.Compute()[bears].Keywords.Should().BeEmpty("unattached, it affects nothing");

        b.Attach(spear, bears);

        var view = b.Compute();
        view[bears].Keywords.Should().BeEquivalentTo(["Trample", "Lifelink"]);
        view[bears].PowerToughness().Should().Be((3, 3));
    }

    /// <summary>Agatha's Soul Cauldron's grant is its static ability's effect: once the Cauldron
    /// has left the battlefield there is no ability to generate it (CR 611.3a).</summary>
    [Fact]
    public void Rule613_1f_AStaticGrant_EndsWhenItsSourceIsGone()
    {
        var granted = new AbilityDef.Other("{T}: Add one mana of any color.");
        var b = new LayerBoard();
        var cauldron = b.Add(b.Alice, Permanent("Agatha's Soul Cauldron", CardType.Artifact).WithAbilities(
            Static(Selector.Permanents(CreaturesYouControl), new LayerPart.Abilities(AbilityChange.Add(granted)))));
        var bears = b.Add(b.Alice, GrizzlyBears);
        b.Compute()[bears].Abilities.Should().ContainSingle(a => a.Def.Equals(granted));

        b.Remove(cauldron);

        b.Compute()[bears].Abilities.Should().BeEmpty();
    }

    internal static ObjectCharacteristics Shadowspear =>
        (Permanent("Shadowspear", CardType.Artifact) with { Subtypes = [CardSubtype.Equipment], Supertypes = [CardSupertype.Legendary] })
        .WithAbilities(Static(Selector.AttachedTo, Has("Trample", "Lifelink"), Gets(1, 1)));
}
