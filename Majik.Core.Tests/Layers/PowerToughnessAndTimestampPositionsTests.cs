using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Xunit;
using static Majik.Core.Tests.Layers.LayerBoard;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4584 — the positions of <c>Cr613PowerToughnessInAGameTests</c> and
/// <c>Cr613TimestampInAGameTests</c>, as data.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class PowerToughnessAndTimestampPositionsTests
{
    /// <summary>Mutavault animated has every creature type, so it is a Merfolk and Lord of
    /// Atlantis gives it +1/+1 and islandwalk.</summary>
    [Fact]
    public void Rule613_4c_AnimatedMutavault_IsAMerfolk_ForLordOfAtlantis()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, LordOfAtlantis);
        var vault = b.Add(b.Alice, Mutavault);
        b.AnimateMutavault(b.Alice, vault);

        var view = b.Compute();

        view[vault].PowerToughness().Should().Be((3, 3));
        view[vault].Keywords.Should().Contain("Islandwalk");
    }

    /// <summary>A +1/+1 counter stays on a land when its animation has ended, gives it no power
    /// or toughness while it is not a creature (CR 208.3), and applies again when it is one.</summary>
    [Fact]
    public void Rule613_4c_ACounterOnAnAnimatedLand_StaysAndAppliesWhenItIsACreatureAgain()
    {
        var b = new LayerBoard();
        var inkmoth = b.Add(b.Alice, InkmothNexus);
        b.PutCounters(inkmoth, CounterType.PlusOnePlusOne);

        b.Compute()[inkmoth].PowerToughness().Should().BeNull();

        b.AnimateInkmoth(b.Alice, inkmoth);

        b.Compute()[inkmoth].PowerToughness().Should().Be((2, 2));
    }

    /// <summary>Bonesplitter on a Mutavault whose animation has ended: the land is not a
    /// creature in the view (so CR 704.5n unattaches the Equipment) and has no power.</summary>
    [Fact]
    public void Rule704_5n_EquipmentOnALandThatStoppedBeingACreature_GivesItNoPower()
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Alice, Mutavault);
        var splitter = b.Add(b.Alice,
            (Permanent("Bonesplitter", CardType.Artifact) with { Subtypes = [CardSubtype.Equipment] })
            .WithAbilities(Static(Selector.AttachedTo, Gets(2, 0))));
        b.Attach(splitter, vault);

        var view = b.Compute();

        view[vault].Is(CardType.Creature).Should().BeFalse();
        view[vault].PowerToughness().Should().BeNull();
    }

    /// <summary>Two layer 7b effects on one object: the later one wins (CR 613.7), in either order.</summary>
    [Theory]
    [InlineData(true, 5, 5)]
    [InlineData(false, 1, 1)]
    public void Rule613_7_TwoSetBaseEffects_TheLaterOneWins(bool fiveLast, int power, int toughness)
    {
        var b = new LayerBoard();
        var oven = b.Add(b.Alice, Permanent("Witch's Oven", CardType.Artifact));
        void Karn() => b.ResolveOn(b.Alice, oven, IsAlso(CardType.Creature), BaseIs(1, 1));
        void Tezzeret() => b.ResolveOn(b.Alice, oven, IsAlso(CardType.Creature), BaseIs(5, 5));
        if (fiveLast) { Karn(); Tezzeret(); } else { Tezzeret(); Karn(); }

        b.Compute()[oven].PowerToughness().Should().Be((power, toughness));
    }

    /// <summary>Wandering Fumarole animated (1/4), +2/+2, switch, +2/+2 again: every 7c effect
    /// applies before the 7d switch whatever the timestamps, so it is 5/8 switched: 8/5.</summary>
    [Fact]
    public void Rule613_4d_PumpSwitchPump_AllModificationsApplyBeforeTheSwitch()
    {
        var b = new LayerBoard();
        var fumarole = b.Add(b.Alice, Land("Wandering Fumarole"));
        b.ResolveOn(b.Alice, fumarole, IsAlso(CardType.Creature, CardSubtype.Elemental), BaseIs(1, 4));
        b.ResolveOn(b.Alice, fumarole, Gets(2, 2));
        b.ResolveOn(b.Alice, fumarole, new LayerPart.PtSwitch());
        b.ResolveOn(b.Alice, fumarole, Gets(2, 2));

        b.Compute()[fumarole].PowerToughness().Should().Be((8, 5));
    }

    /// <summary>The other half of the row: a -0/-1 counter is a 7c modification (CR 613.4c), so
    /// it lowers toughness before the switch: a 0/5 with two of them is 0/3, switched 3/0.
    /// Applying counters after the switch would give 5/-2.</summary>
    [Fact]
    public void Rule613_4d_ASwitchWithAnAsymmetricCounter_CountsTheCounterFirst()
    {
        var b = new LayerBoard();
        var wall = b.Add(b.Alice, Creature("Wall of Roots", 0, 5, CardSubtype.Plant, CardSubtype.Wall));
        b.PutCounters(wall, CounterType.MinusZeroMinusOne, 2);
        b.ResolveOn(b.Alice, wall, new LayerPart.PtSwitch());

        b.Compute()[wall].PowerToughness().Should().Be((3, 0));
    }

    /// <summary>"Creatures you control get +2/+0 until end of turn" affects only the creatures
    /// there when it resolved (CR 611.2c): one that arrives afterwards is not in the set.</summary>
    [Fact]
    public void Rule611_2c_APumpUntilEndOfTurn_DoesNotReachACreatureThatArrivesAfterIt()
    {
        var b = new LayerBoard();
        var first = b.Add(b.Alice, GrizzlyBears);
        b.Resolve(b.Alice, first, [first], Gets(2, 0));
        var second = b.Add(b.Alice, GrizzlyBears);

        var view = b.Compute();

        view[first].PowerToughness().Should().Be((4, 2));
        view[second].PowerToughness().Should().Be((2, 2));
    }

    /// <summary>A locked effect does not follow the card to a new object (CR 400.7): the same
    /// card back on the battlefield is not affected.</summary>
    [Fact]
    public void Rule400_7_ALockedEffect_DoesNotApplyToTheCardsNextObject()
    {
        var b = new LayerBoard();
        var first = b.Add(b.Alice, GrizzlyBears);
        b.Resolve(b.Alice, first, [first], Gets(-5, -5));
        b.Remove(first);
        var returned = new ObjectRef(first.CardId, first.Incarnation + 2);
        b.Change(b.Add(b.Alice, GrizzlyBears), o => o with { Ref = returned });

        b.Compute()[returned].PowerToughness().Should().Be((2, 2));
    }

    /// <summary>A static anthem applies to a creature that arrives later (CR 611.3a).</summary>
    [Fact]
    public void Rule611_3a_AStaticAnthem_ReachesACreatureThatArrivesAfterIt()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, AnthemOfChampions);
        var bears = b.Add(b.Alice, GrizzlyBears);

        b.Compute()[bears].PowerToughness().Should().Be((3, 3));
    }

    // ---- CR 613.7 timestamps ----

    /// <summary>"Loses all abilities" first, Lord of Atlantis after it: the Lord's layer 6 grant
    /// has the Lord's later timestamp (CR 613.7a), so the Drowner loses vigilance and then gains
    /// islandwalk.</summary>
    [Fact]
    public void Rule613_7a_ALordNewerThanTheAbilityRemoval_GrantsItsKeywordAfterIt()
    {
        var b = new LayerBoard();
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        b.Trickster(b.Bob, drowner);
        b.Add(b.Alice, LordOfAtlantis);

        var view = b.Compute();

        view[drowner].Keywords.Should().BeEquivalentTo(["Islandwalk"]);
        view[drowner].PowerToughness().Should().Be((3, 2));
    }

    /// <summary>The other order: the Lord is older than the removal, so the removal applies after
    /// the grant and takes islandwalk away. The +1/+1 is layer 7c and the Lord keeps its ability.</summary>
    [Fact]
    public void Rule613_7a_ALordOlderThanTheAbilityRemoval_GrantsItsKeywordBeforeIt()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, LordOfAtlantis);
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        b.Trickster(b.Bob, drowner);

        var view = b.Compute();

        view[drowner].Keywords.Should().BeEmpty();
        view[drowner].PowerToughness().Should().Be((3, 2));
    }

    /// <summary>A resolved "+1/+0 and gains first strike" and a resolved "loses all abilities":
    /// whichever resolved later applies later in layer 6 (CR 613.7b).</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Rule613_7b_AGrantAndARemoval_ApplyInTheOrderTheyResolved(bool grantFirst, bool hasFirstStrike)
    {
        var b = new LayerBoard();
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        void Heroism() => b.ResolveOn(b.Alice, drowner, Gets(1, 0), Has("First strike"));
        void Removal() => b.Trickster(b.Bob, drowner);
        if (grantFirst) { Heroism(); Removal(); } else { Removal(); Heroism(); }

        var view = b.Compute();

        view[drowner].HasKeyword("First strike").Should().Be(hasFirstStrike);
        view[drowner].HasKeyword("Vigilance").Should().BeFalse();
        view[drowner].PowerToughness().Should().Be((3, 1));
    }

    /// <summary>A flying counter is a layer 6 effect with the stamp it was put with (CR 122.1b,
    /// 613.7c): put after the removal it gives flying, put before it does not.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Rule613_7c_AFlyingCounter_AppliesByItsOwnTimestamp(bool counterAfterRemoval, bool flies)
    {
        var b = new LayerBoard();
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        void Counter() => b.PutCounters(drowner, new CounterType("Flying"));
        void Removal() => b.Trickster(b.Bob, drowner);
        if (counterAfterRemoval) { Removal(); Counter(); } else { Counter(); Removal(); }

        var view = b.Compute();

        view[drowner].HasKeyword("Flying").Should().Be(flies);
        view[drowner].HasKeyword("Vigilance").Should().BeFalse("the removal applied to it");
    }

    /// <summary>An Equipment gets a new timestamp as it becomes attached (CR 613.7e): equipped
    /// after the removal, its keywords apply after it; equipped before, they are removed. The
    /// Equipment itself entered before the removal in both.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Rule613_7e_AnEquipmentsGrant_AppliesByWhenItWasAttached(bool equipAfterRemoval, bool hasKeywords)
    {
        var b = new LayerBoard();
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        var spear = b.Add(b.Alice, AbilityLayerPositionsTests.Shadowspear);
        void Equip() => b.Attach(spear, drowner);
        void Removal() => b.Trickster(b.Bob, drowner);
        if (equipAfterRemoval) { Removal(); Equip(); } else { Equip(); Removal(); }

        var view = b.Compute();

        view[drowner].HasKeyword("Trample").Should().Be(hasKeywords);
        view[drowner].HasKeyword("Lifelink").Should().Be(hasKeywords);
        view[drowner].PowerToughness().Should().Be((3, 2), "the +1/+1 is layer 7c either way");
    }

    /// <summary>A permanent turned face up gets a new timestamp (CR 613.7f): a Lord turned up
    /// after the removal grants its keyword after it.</summary>
    [Fact]
    public void Rule613_7f_ALordTurnedFaceUpAfterTheAbilityRemoval_GrantsItsKeywordAfterIt()
    {
        var b = new LayerBoard();
        var faceDown = b.Add(b.Alice, Creature(string.Empty, 2, 2));
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        b.Trickster(b.Bob, drowner);
        b.Compute()[drowner].Keywords.Should().BeEmpty();

        b.Change(faceDown, o => o with { Printed = LordOfAtlantis with { Controller = b.Alice }, Timestamp = b.Tick() });

        b.Compute()[drowner].Keywords.Should().BeEquivalentTo(["Islandwalk"]);
    }

    /// <summary>Two objects that entered at once are stamped in the order the active player's
    /// come first, then by that player's choice (CR 613.7m). Dryad of the Ilysian Grove first and
    /// Harbinger of the Seas later: Mutavault is only an Island. The other way round it is
    /// every basic land type.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rule613_7m_TheOrderOfTheStamps_DecidesBetweenTwoLandTypeEffects(bool dryadFirst)
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Alice, Mutavault);
        if (dryadFirst) { b.Add(b.Alice, DryadOfTheIlysianGrove); b.Add(b.Bob, HarbingerOfTheSeas); }
        else { b.Add(b.Bob, HarbingerOfTheSeas); b.Add(b.Alice, DryadOfTheIlysianGrove); }

        var subtypes = b.Compute()[vault].Subtypes;

        if (dryadFirst) subtypes.Should().BeEquivalentTo([CardSubtype.Island]);
        else subtypes.Should().BeEquivalentTo(FiveBasicTypes);
    }

    /// <summary>CR 613.7a, first sentence, the later half: a static ability an effect gave the
    /// object has that effect's timestamp when it is later than the object's. Shifting Woodland
    /// is older than Dryad of the Ilysian Grove. As a copy of Blood Moon made after the Dryad
    /// entered, its effect is the later one and Mutavault is only a Mountain; with Blood Moon's
    /// ability as its own, the Dryad is later and Mutavault has every basic land type.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rule613_7a_AnAbilityAnEffectGave_HasTheEffectsTimestamp_WhenThatIsLater(bool gainedAfterTheDryad)
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Alice, Mutavault);
        var woodland = b.Add(b.Alice, Land("Shifting Woodland"));
        b.Add(b.Alice, DryadOfTheIlysianGrove);
        var copied = gainedAfterTheDryad ? b.Tick() : default;
        b.Change(woodland, o => o with
        {
            Printed = BloodMoon with
            {
                Controller = b.Alice,
                Abilities = [.. BloodMoon.Abilities.Select(a => AbilityInstance.Copied(a.Def, copied))],
            },
        });

        var subtypes = b.Compute()[vault].Subtypes;

        if (gainedAfterTheDryad) subtypes.Should().BeEquivalentTo([CardSubtype.Mountain]);
        else subtypes.Should().BeEquivalentTo(FiveBasicTypes);
    }

    /// <summary>CR 613.7a, second sentence: an object with two static abilities effects gave it,
    /// "base 1/1" and later "base 5/5", is 5/5. When the object itself is stamped again (it
    /// became attached, was turned face up, transformed), the effects of both abilities have
    /// its new stamp and keep their relative order: it is still 5/5.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rule613_7a_AnObjectStampedAgain_KeepsTheOrderOfTheAbilitiesItWasGiven(bool stampedAgain)
    {
        var b = new LayerBoard();
        var golem = b.Add(b.Alice, Creature("Golem", 3, 3));
        var first = b.Tick();
        var second = b.Tick();
        b.Change(golem, o => o with
        {
            Printed = o.Printed with
            {
                Abilities = o.Printed.Abilities
                    .Add(AbilityInstance.Copied(Static(Selector.Source, BaseIs(1, 1)), first))
                    .Add(AbilityInstance.Copied(Static(Selector.Source, BaseIs(5, 5)), second)),
            },
        });
        if (stampedAgain) b.Change(golem, o => o with { Timestamp = b.Tick() });

        b.Compute()[golem].PowerToughness().Should().Be((5, 5));
    }

    /// <summary>CR 613.7n — an effect puts an object onto the battlefield and sets one of its
    /// characteristics (CR 611.2e). The object is stamped as it enters and the effect as it is
    /// created, after it, so the effect applies after the object's own static ability: "base
    /// 5/5" from the effect wins over the object's own "base 1/1". No implemented card puts
    /// the two in one layer, so this is the rule's only test.</summary>
    [Fact]
    public void Rule613_7n_TheEffectThatPutTheObjectOntoTheBattlefield_AppliesAfterItsOwnStaticAbility()
    {
        var b = new LayerBoard();
        var golem = b.Add(b.Alice, Creature("Golem", 3, 3).WithAbilities(Static(Selector.Source, BaseIs(1, 1))));
        var entered = b.State.Find(golem)!.Timestamp;

        var created = b.ResolveOn(b.Alice, golem, BaseIs(5, 5));

        (created.Timestamp > entered).Should().BeTrue("the object is stamped first (CR 613.7n)");
        b.Compute()[golem].PowerToughness().Should().Be((5, 5));
    }
}
