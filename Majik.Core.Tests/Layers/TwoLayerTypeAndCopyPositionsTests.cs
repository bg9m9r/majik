using FluentAssertions;
using Majik.Core.Zones;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using static Majik.Core.Tests.Layers.LayerBoard;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4584 — the positions of <c>Cr613TwoLayerEffectsInAGameTests</c>,
/// <c>Cr613TypeLayerInAGameTests</c> and <c>Cr707CopyInAGameTests</c>, as data.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class TwoLayerTypeAndCopyPositionsTests
{
    // ---- One effect with parts in two or more layers (CR 613.6) ----

    /// <summary>Layers 1 and 7a. A copy of Tarmogoyf that is an artifact in addition: the copied
    /// characteristic-defining ability sets its power and toughness in 7a.</summary>
    [Fact]
    public void Rule613_4a_ACopyOfTarmogoyf_AppliesTheCopiedCdaInLayer7a()
    {
        var b = new LayerBoard();
        b.Add(b.Bob, GrizzlyBears, ZoneType.Graveyard);
        b.Add(b.Bob, Basic(CardSubtype.Forest), ZoneType.Graveyard);
        var metamorph = b.Add(b.Alice, Creature("Phyrexian Metamorph", 0, 0, CardSubtype.Phyrexian, CardSubtype.Shapeshifter)
            with { Types = [CardType.Artifact, CardType.Creature] });
        b.ResolveOn(b.Alice, metamorph, new LayerPart.Copy(CopySpec.Of(Tarmogoyf, c => c with { Types = c.Types.Add(CardType.Artifact) })));

        var view = b.Compute();

        view[metamorph].Name.Should().Be("Tarmogoyf");
        view[metamorph].Types.Should().BeEquivalentTo([CardType.Artifact, CardType.Creature]);
        view[metamorph].Subtypes.Should().BeEquivalentTo([CardSubtype.Lhurgoyf]);
        view[metamorph].PowerToughness().Should().Be((2, 3));
        view[metamorph].Controller.Should().Be(b.Alice, "control is not a copiable value (CR 707.2)");
    }

    /// <summary>Layers 2, 6 and 7c. "Gain control ... It gets +2/+0 and gains haste until end of
    /// turn": all three parts apply to the one creature; without the effect, none does.</summary>
    [Fact]
    public void Rule613_6_ControlHasteAndPump_ApplyToOneCreature_AndEndTogether()
    {
        var b = new LayerBoard();
        var bears = b.Add(b.Bob, GrizzlyBears);
        var whispers = b.ResolveOn(b.Alice, bears, new LayerPart.Control(PlayerSelector.You), Has("Haste"), Gets(2, 0));

        var during = b.Compute()[bears];
        during.Controller.Should().Be(b.Alice);
        during.Keywords.Should().Contain("Haste");
        during.PowerToughness().Should().Be((4, 2));

        var after = LayerEngine.Compute(b.State, b.Effects.Where(e => !ReferenceEquals(e, whispers)).ToList())[bears];
        after.Should().BeSameAs(b.State.Find(bears)!.Printed);
    }

    /// <summary>Layers 4 and 7b, with a set that is read, not locked: "each noncreature artifact
    /// is an artifact creature with base power and toughness 3/3". After the layer 4 part the
    /// artifact no longer matches "noncreature"; the 7b part still applies to it, because the
    /// set was fixed when the first part applied (CR 613.6).</summary>
    [Fact]
    public void Rule613_6_AnEffectsLaterPart_AppliesToTheSetItsFirstPartFixed()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, Permanent("March of the Machines", CardType.Enchantment).WithAbilities(
            Static(Selector.Permanents(ObjectFilter.Is(CardType.Artifact) & !ObjectFilter.Is(CardType.Creature)),
                IsAlso(CardType.Creature), BaseIs(3, 3))));
        var oven = b.Add(b.Alice, Permanent("Witch's Oven", CardType.Artifact));
        var thopter = b.Add(b.Alice, Ornithopter);

        var view = b.Compute();

        view[oven].Types.Should().BeEquivalentTo([CardType.Artifact, CardType.Creature]);
        view[oven].PowerToughness().Should().Be((3, 3));
        view[thopter].PowerToughness().Should().Be((0, 2), "an artifact creature was never in the set");
    }

    /// <summary>Layers 4, 5, 6 and 7b. Celestial Colonnade's animation: a 4/4 white and blue
    /// Elemental creature with flying and vigilance that is still a land.</summary>
    [Fact]
    public void Rule613_6_ColonnadesAnimation_AppliesTypeColorAbilitiesAndPowerToughness()
    {
        var b = new LayerBoard();
        var colonnade = b.Add(b.Alice, Land("Celestial Colonnade"));
        b.ResolveOn(b.Alice, colonnade,
            IsAlso(CardType.Creature, CardSubtype.Elemental),
            new LayerPart.Color(ColorChange.Set(ManaColor.White, ManaColor.Blue)),
            Has("Flying", "Vigilance"),
            BaseIs(4, 4));

        var view = b.Compute()[colonnade];

        view.Types.Should().BeEquivalentTo([CardType.Land, CardType.Creature]);
        view.Subtypes.Should().BeEquivalentTo([CardSubtype.Elemental]);
        view.Colors.Should().BeEquivalentTo([ManaColor.White, ManaColor.Blue]);
        view.Keywords.Should().BeEquivalentTo(["Flying", "Vigilance"]);
        view.PowerToughness().Should().Be((4, 4));
    }

    /// <summary>Layers 6 and 7c. Colossus Hammer's "+10/+10 and loses flying", on an Ornithopter
    /// under Empyrean Eagle: the creature loses flying, so the Eagle's bonus for flyers is gone
    /// while the Hammer's stays.</summary>
    [Fact]
    public void Rule613_6_ColossusHammer_RemovesFlyingAndAddsPowerToughness()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, EmpyreanEagle);
        var thopter = b.Add(b.Alice, Ornithopter);
        var hammer = b.Add(b.Alice,
            (Permanent("Colossus Hammer", CardType.Artifact) with { Subtypes = [CardSubtype.Equipment] })
            .WithAbilities(Static(Selector.AttachedTo, new LayerPart.Abilities(AbilityChange.RemoveKeyword("Flying")), Gets(10, 10))));
        b.Attach(hammer, thopter);

        var view = b.Compute();

        view[thopter].Keywords.Should().BeEmpty();
        view[thopter].PowerToughness().Should().Be((10, 12));
    }

    /// <summary>A static ability's layer 4 effect, from a source that loses its abilities in
    /// layer 6: it has applied before the ability is removed, so the lands stay Islands (CR 613.6).</summary>
    [Fact]
    public void Rule613_6_ALayer4EffectOfAStaticAbility_SurvivesTheSourceLosingItInLayer6()
    {
        var b = new LayerBoard();
        var harbinger = b.Add(b.Bob, HarbingerOfTheSeas);
        var vault = b.Add(b.Alice, Mutavault);
        b.Trickster(b.Alice, harbinger);

        var view = b.Compute();

        view[harbinger].Abilities.Should().BeEmpty();
        view[vault].Subtypes.Should().BeEquivalentTo([CardSubtype.Island]);
    }

    /// <summary>An effect whose ability is removed after its first part applied goes on in its
    /// later sublayers, on the same objects (CR 613.6): a creature with "other creatures you
    /// control are blue and get +1/+1" that loses all abilities in layer 6 still gives the +1/+1
    /// in 7c, because the effect started in layer 5.</summary>
    [Fact]
    public void Rule613_6_AnEffectThatStarted_GoesOnAfterItsAbilityIsRemoved()
    {
        var b = new LayerBoard();
        var captain = b.Add(b.Alice, Creature("Synthetic Captain", 2, 2, CardSubtype.Human).WithAbilities(
            Static(Selector.Permanents(CreaturesYouControl & ObjectFilter.Other),
                new LayerPart.Color(ColorChange.Set(ManaColor.Blue)), Gets(1, 1))));
        var bears = b.Add(b.Alice, GrizzlyBears);
        b.Trickster(b.Bob, captain);

        var view = b.Compute();

        view[captain].Abilities.Should().BeEmpty();
        view[bears].Colors.Should().BeEquivalentTo([ManaColor.Blue]);
        view[bears].PowerToughness().Should().Be((3, 3));
    }

    // ---- Layer 4 ----

    /// <summary>Blood Moon older than Urborg: Blood Moon applies first by timestamp, Urborg
    /// becomes a Mountain and loses its ability (CR 305.7) before its effect could start.</summary>
    [Fact]
    public void Rule613_8a_UrborgPlayedAfterBloodMoon_UrborgIsAMountain_AndNoLandIsASwamp()
    {
        var b = new LayerBoard();
        b.Add(b.Bob, BloodMoon);
        var urborg = b.Add(b.Alice, Urborg);
        var forest = b.Add(b.Alice, Basic(CardSubtype.Forest));
        var vault = b.Add(b.Alice, Mutavault);

        var view = b.Compute();

        view[urborg].Subtypes.Should().BeEquivalentTo([CardSubtype.Mountain]);
        view[urborg].Supertypes.Should().Contain(CardSupertype.Legendary, "supertypes stay (CR 305.7)");
        view[urborg].Abilities.Select(a => a.Def).Should().Equal(new AbilityDef.BasicLandMana(CardSubtype.Mountain));
        view[vault].Subtypes.Should().BeEquivalentTo([CardSubtype.Mountain]);
        view[forest].Subtypes.Should().BeEquivalentTo([CardSubtype.Forest]);
    }

    /// <summary>Urborg older than Blood Moon. Urborg's effect depends on Blood Moon's (applying
    /// Blood Moon removes Urborg's ability, CR 613.8a), so Blood Moon still applies first: no
    /// land is a Swamp. Timestamp order alone makes the basic lands Swamps.</summary>
    [Fact]
    public void Rule613_8a_BloodMoonCastAfterUrborg_UrborgIsAMountain_AndNoLandIsASwamp()
    {
        var b = new LayerBoard();
        var urborg = b.Add(b.Alice, Urborg);
        var forest = b.Add(b.Alice, Basic(CardSubtype.Forest));
        b.Add(b.Bob, BloodMoon);

        var view = b.Compute();

        view[urborg].Subtypes.Should().BeEquivalentTo([CardSubtype.Mountain]);
        ExpectedFailure.Because(LayerEngineIssues.Dependency, () =>
            view[forest].Subtypes.Should().BeEquivalentTo([CardSubtype.Forest], "Urborg's effect never starts (CR 613.8a)"));
    }

    /// <summary>Blood Moon replaces Dryad Arbor's land type only: it stays a green 1/1 Dryad
    /// creature (CR 305.7).</summary>
    [Fact]
    public void Rule305_7_DryadArborUnderBloodMoon_IsAGreenMountainDryadCreature()
    {
        var b = new LayerBoard();
        var arbor = b.Add(b.Alice, new ObjectCharacteristics
        {
            Name = "Dryad Arbor",
            Types = [CardType.Land, CardType.Creature],
            Subtypes = [CardSubtype.Forest, CardSubtype.Dryad],
            Colors = [ManaColor.Green],
            Power = 1,
            Toughness = 1,
        });
        b.Add(b.Bob, BloodMoon);

        var view = b.Compute()[arbor];

        view.Types.Should().BeEquivalentTo([CardType.Land, CardType.Creature]);
        view.Subtypes.Should().BeEquivalentTo([CardSubtype.Mountain, CardSubtype.Dryad]);
        view.Colors.Should().BeEquivalentTo([ManaColor.Green]);
        view.PowerToughness().Should().Be((1, 1));
    }

    /// <summary>Mutavault animated by its resolved ability, then Blood Moon: the animation is
    /// not an ability of Mutavault's rules text, so Blood Moon does not end it (CR 305.7,
    /// 611.2c). Mutavault is a 2/2 Mountain creature.</summary>
    [Fact]
    public void Rule305_7_MutavaultAnimatedThenBloodMoon_StaysA2x2CreatureThatIsAMountain()
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Alice, Mutavault);
        b.AnimateMutavault(b.Alice, vault);
        b.Add(b.Bob, BloodMoon);

        var view = b.Compute()[vault];

        view.Types.Should().BeEquivalentTo([CardType.Land, CardType.Creature]);
        view.Subtypes.Should().Contain([CardSubtype.Mountain, CardSubtype.Merfolk]);
        view.PowerToughness().Should().Be((2, 2));
        view.Abilities.Select(a => a.Def).Should().Equal([new AbilityDef.BasicLandMana(CardSubtype.Mountain)],
            "it lost the ability of its rules text");
    }

    /// <summary>A land an effect gave an ability keeps it under Blood Moon: CR 305.7 removes the
    /// abilities of its rules text only. (Layer 6 is after layer 4 in any case.)</summary>
    [Fact]
    public void Rule305_7_AnAbilityAnotherEffectGave_StaysUnderBloodMoon()
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Alice, Mutavault);
        b.Add(b.Bob, BloodMoon);
        b.ResolveOn(b.Alice, vault, Has("Hexproof"));

        b.Compute()[vault].Keywords.Should().BeEquivalentTo(["Hexproof"]);
    }

    // ---- Layer 1 (CR 707) ----

    /// <summary>A copy of an animated Mutavault copies the printed land: the animation is not a
    /// copiable value (CR 707.2), so the copy is an artifact land and not a creature.</summary>
    [Fact]
    public void Rule707_2_ACopyOfAnAnimatedManland_IsAnArtifactLandThatIsNotACreature()
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Bob, Mutavault);
        b.AnimateMutavault(b.Bob, vault);
        var metamorph = b.Add(b.Alice, Creature("Phyrexian Metamorph", 0, 0, CardSubtype.Phyrexian));
        b.ResolveOn(b.Alice, metamorph, new LayerPart.Copy(CopySpec.Of(
            b.State.Find(vault)!.Printed, c => c with { Types = c.Types.Add(CardType.Artifact) })));

        var view = b.Compute();

        view[metamorph].Name.Should().Be("Mutavault");
        view[metamorph].Types.Should().BeEquivalentTo([CardType.Artifact, CardType.Land]);
        view[metamorph].PowerToughness().Should().BeNull();
        view[vault].Is(CardType.Creature).Should().BeTrue();
    }

    /// <summary>Spark Double copying a legendary creature: "it isn't legendary" is part of the
    /// copy effect (CR 707.9b); it enters with an extra +1/+1 counter, which is not copied.</summary>
    [Fact]
    public void Rule707_9b_SparkDoubleOfALegend_IsNotLegendary_AndHasItsCounter()
    {
        var kataki = Creature("Kataki, War's Wage", 2, 1, CardSubtype.Spirit) with { Supertypes = [CardSupertype.Legendary] };
        var b = new LayerBoard();
        var original = b.Add(b.Alice, kataki);
        var spark = b.Add(b.Alice, Creature("Spark Double", 0, 0, CardSubtype.Illusion));
        b.ResolveOn(b.Alice, spark, new LayerPart.Copy(CopySpec.Of(kataki, c => c with { Supertypes = c.Supertypes.Remove(CardSupertype.Legendary) })));
        b.PutCounters(spark, CounterType.PlusOnePlusOne);

        var view = b.Compute();

        view[spark].Name.Should().Be("Kataki, War's Wage");
        view[spark].Supertypes.Should().BeEmpty();
        view[spark].PowerToughness().Should().Be((3, 2));
        view[original].Supertypes.Should().Contain(CardSupertype.Legendary);
    }

    /// <summary>A copy has the copied static ability as its own: a copy of an anthem creature
    /// boosts its own controller's creatures, with the copy effect's timestamp (CR 613.7a).</summary>
    [Fact]
    public void Rule707_2_ACopiedStaticAbility_GeneratesItsEffectFromTheCopy()
    {
        var b = new LayerBoard();
        var clone = b.Add(b.Bob, Creature("Clone", 0, 0, CardSubtype.Shapeshifter));
        var bobs = b.Add(b.Bob, GrizzlyBears);
        var alices = b.Add(b.Alice, GrizzlyBears);
        b.ResolveOn(b.Bob, clone, new LayerPart.Copy(CopySpec.Of(
            Creature("Benalish Marshal", 3, 3, CardSubtype.Human).WithAbilities(
                Static(Selector.Permanents(CreaturesYouControl & ObjectFilter.Other), Gets(1, 1))))));

        var view = b.Compute();

        view[clone].PowerToughness().Should().Be((3, 3));
        view[bobs].PowerToughness().Should().Be((3, 3));
        view[alices].PowerToughness().Should().Be((2, 2));
    }
}
