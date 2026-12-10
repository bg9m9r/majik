using System.Reflection;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Xunit;
using static Majik.Core.Tests.Layers.LayerBoard;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4586 — CR 613.8, dependency. <see cref="LayerEngine"/> finds it by trying:
/// within one sublayer, an effect depends on another when applying the other
/// first would change whether the effect exists, what it applies to or what it
/// does to those objects (613.8a). No effect says what it depends on. A loop
/// goes by timestamp (613.8b), and the order is worked out again after each
/// effect is applied (613.8c).
/// <para>The first positions that need it are in the files of their layer:
/// Blood Moon and Urborg (<see cref="TwoLayerTypeAndCopyPositionsTests"/>), a
/// lord under Dress Down (<see cref="AbilityLayerPositionsTests"/>) and a lord
/// that loses its abilities (<see cref="ControlZonesAndDependencyPositionsTests"/>).</para>
/// </summary>
[Trait("Category", "LayerEngine")]
[Trait("Category", "Guard")]
public sealed class DependencyPositionsTests
{
    private static readonly ObjectFilter Creatures = ObjectFilter.Is(CardType.Creature);
    private static readonly ObjectFilter Lands = ObjectFilter.Is(CardType.Land);
    private static readonly ObjectFilter Artifacts = ObjectFilter.Is(CardType.Artifact);

    /// <summary>"Nonland permanents you control are artifacts in addition to their other types."</summary>
    private static ObjectCharacteristics EncroachingMycosynth => Permanent("Encroaching Mycosynth", CardType.Artifact)
        .WithAbilities(Static(Selector.Permanents(!Lands & ObjectFilter.YouControl), IsAlso(CardType.Artifact)));

    /// <summary>Synthetic "artifacts are creatures" (matrix row 17): "Each noncreature artifact
    /// is an artifact creature with base power and toughness 3/3."</summary>
    private static ObjectCharacteristics ArtifactsAreCreatures => Permanent("Artifacts Are Creatures", CardType.Enchantment)
        .WithAbilities(Static(Selector.Permanents(Artifacts & !Creatures), IsAlso(CardType.Creature), BaseIs(3, 3)));

    /// <summary>"All creatures lose all abilities and have base power and toughness 1/1."</summary>
    private static ObjectCharacteristics Humility => Permanent("Humility", CardType.Enchantment)
        .WithAbilities(Static(Selector.Permanents(Creatures), LosesAllAbilities, BaseIs(1, 1)));

    /// <summary>Synthetic Opalescence (matrix row 4): "Each other enchantment is a creature in
    /// addition to its other types and has base power and toughness 4/4" (Humility's mana value).</summary>
    private static ObjectCharacteristics Opalescence => Permanent("Opalescence", CardType.Enchantment)
        .WithAbilities(Static(
            Selector.Permanents(ObjectFilter.Is(CardType.Enchantment) & ObjectFilter.Other), IsAlso(CardType.Creature), BaseIs(4, 4)));

    private static ObjectCharacteristics Named(string name, ObjectFilter these, params LayerPart[] parts) =>
        Permanent(name, CardType.Enchantment).WithAbilities(Static(Selector.Permanents(these), parts));

    private static LayerPart IsAlsoA(params CardSubtype[] subtypes) => new LayerPart.Type(TypeChange.Add(subtypes: subtypes));

    private static LayerPart Becomes(ManaColor color) => new LayerPart.Color(ColorChange.Set(color));

    // ---- CR 613.8a: what the effect applies to ----

    /// <summary>Matrix row 17. "Artifacts are creatures" asks which permanents are artifacts,
    /// and the Mycosynth changes the answer in the same layer: the first depends on the second
    /// (CR 613.8a), so the Mycosynth applies first whichever came first. By timestamp alone the
    /// older "artifacts are creatures" would fix its set (CR 613.6) before the enchantment is an
    /// artifact.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rule613_8a_ArtifactsAreCreatures_WaitsForTheEffectThatMakesArtifacts(bool mycosynthFirst)
    {
        var b = new LayerBoard();
        if (mycosynthFirst) b.Add(b.Alice, EncroachingMycosynth);
        b.Add(b.Bob, ArtifactsAreCreatures);
        if (!mycosynthFirst) b.Add(b.Alice, EncroachingMycosynth);
        var mine = b.Add(b.Alice, Permanent("Glorious Anthem", CardType.Enchantment));
        var theirs = b.Add(b.Bob, Permanent("Glorious Anthem", CardType.Enchantment));
        var land = b.Add(b.Alice, Basic(CardSubtype.Forest));

        var view = b.Compute();

        view[mine].Types.Should().BeEquivalentTo([CardType.Enchantment, CardType.Artifact, CardType.Creature]);
        view[mine].PowerToughness().Should().Be((3, 3));
        view[theirs].Types.Should().BeEquivalentTo([CardType.Enchantment], "Bob's permanents are not artifacts");
        view[land].Types.Should().BeEquivalentTo([CardType.Land]);
    }

    /// <summary>Matrix row 4, both orders. Opalescence makes Humility a creature in layer 4;
    /// Humility then removes its own ability in layer 6, and its effect goes on into 7b all the
    /// same (CR 613.6). In 7b neither effect changes what the other applies to or does, so
    /// there is no dependency and the later stamp wins (CR 613.7): Humility is 4/4 when
    /// Opalescence is newer and 1/1 when Humility is.</summary>
    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 1)]
    public void Rule613_7_HumilityAndOpalescence_HaveNoDependency_TheLaterBaseWins(bool humilityFirst, int size)
    {
        var b = new LayerBoard();
        ObjectRef humility = default;
        if (humilityFirst) humility = b.Add(b.Alice, Humility);
        var opalescence = b.Add(b.Bob, Opalescence);
        if (!humilityFirst) humility = b.Add(b.Alice, Humility);
        var thopter = b.Add(b.Bob, Ornithopter);

        var view = b.Compute();

        view[humility].Is(CardType.Creature).Should().BeTrue();
        view[humility].Abilities.Should().BeEmpty("Humility is a creature and removes its own ability");
        view[humility].PowerToughness().Should().Be((size, size));
        view[opalescence].Is(CardType.Creature).Should().BeFalse("each other enchantment");
        view[opalescence].Abilities.Should().NotBeEmpty();
        view[thopter].Keywords.Should().BeEmpty();
        view[thopter].PowerToughness().Should().Be((1, 1));
    }

    // ---- CR 613.8a: what the effect does ----

    /// <summary>"You control enchanted creature" gives control to the Aura's controller. When
    /// another layer 2 effect gives the Aura itself to Bob, applying that one first changes
    /// what the Aura's effect does (who "you" is), so the Aura's effect depends on it
    /// (CR 613.8a) and Bob ends with the creature. By timestamp alone the older Aura would
    /// hand the creature to Alice before it changed hands.</summary>
    [Fact]
    public void Rule613_8a_AnAuraThatChangesControl_WaitsForTheEffectThatChangesItsController()
    {
        var b = new LayerBoard();
        var bears = b.Add(b.Bob, GrizzlyBears);
        var aura = b.Add(b.Alice, (Permanent("Control Magic", CardType.Enchantment) with { Subtypes = [CardSubtype.Aura] })
            .WithAbilities(Static(Selector.AttachedTo, new LayerPart.Control(PlayerSelector.You))));
        b.Attach(aura, bears);
        b.Compute()[bears].Controller.Should().Be(b.Alice);

        b.ResolveOn(b.Bob, aura, new LayerPart.Control(PlayerSelector.You));

        var view = b.Compute();
        view[aura].Controller.Should().Be(b.Bob);
        view[bears].Controller.Should().Be(b.Bob, "the Aura's controller controls the creature (CR 613.8a)");
    }

    // ---- CR 613.8a(c): characteristic-defining abilities ----

    /// <summary>A characteristic-defining ability and another effect never depend on each
    /// other (CR 613.8a: neither or both). Blood Moon would remove the land's ability
    /// (CR 305.7), but the ability applies first (CR 613.3) and has already made the land a
    /// Goblin when Blood Moon makes it a Mountain.</summary>
    [Fact]
    public void Rule613_8a_ACharacteristicDefiningAbility_DoesNotWaitForAnEffectThatRemovesIt()
    {
        var b = new LayerBoard();
        b.Add(b.Bob, BloodMoon);
        // A creature too: only a creature or kindred object can be a Goblin (CR 205.3d).
        var burrows = Land("Goblin Burrows of Every Kind") with { Types = [CardType.Land, CardType.Creature] };
        var land = b.Add(b.Alice, burrows.WithAbilities(new AbilityDef.Static(
            ContinuousEffectDef.Of(Selector.Source, IsAlsoA(CardSubtype.Goblin)), characteristicDefining: true)));

        var view = b.Compute();

        view[land].Subtypes.Should().BeEquivalentTo([CardSubtype.Goblin, CardSubtype.Mountain]);
        view[land].Abilities.Select(a => a.Def).Should().Equal(new AbilityDef.BasicLandMana(CardSubtype.Mountain));
    }

    // ---- CR 613.8b: loops, and several effects that wait ----

    /// <summary>"Blue creatures are red" and "red creatures are blue": each changes what the
    /// other applies to, a loop, so they apply in timestamp order (CR 613.8b). The older one
    /// recolours its creature; the newer one then finds both.</summary>
    [Theory]
    [InlineData(true, ManaColor.Blue)]
    [InlineData(false, ManaColor.Red)]
    public void Rule613_8b_ALoop_AppliesInTimestampOrder(bool blueBecomesRedFirst, ManaColor both)
    {
        var blueAreRed = Named("Blue Are Red", Creatures & ObjectFilter.Is(ManaColor.Blue), Becomes(ManaColor.Red));
        var redAreBlue = Named("Red Are Blue", Creatures & ObjectFilter.Is(ManaColor.Red), Becomes(ManaColor.Blue));
        var b = new LayerBoard();
        b.Add(b.Alice, blueBecomesRedFirst ? blueAreRed : redAreBlue);
        b.Add(b.Alice, blueBecomesRedFirst ? redAreBlue : blueAreRed);
        var blue = b.Add(b.Alice, GrizzlyBears with { Colors = [ManaColor.Blue] });
        var red = b.Add(b.Bob, GrizzlyBears with { Colors = [ManaColor.Red] });

        var view = b.Compute();

        view[blue].Colors.Should().BeEquivalentTo([both]);
        view[red].Colors.Should().BeEquivalentTo([both]);
    }

    /// <summary>An effect outside the loop that a part of the loop depends on applies before
    /// the loop, though it is the newest: the loop waits as one, then goes by timestamp
    /// (CR 613.8b). "Blue creatures are red" and "red Elves are blue" are the loop; the first
    /// also asks about the Bears that "green creatures are blue" recolours. So: the Bears turn
    /// blue, then red with the blue Elf, and "red Elves are blue" leaves the Bears red. Had the
    /// loop not waited, the Bears would have ended blue.</summary>
    [Fact]
    public void Rule613_8b_ALoopWaitsForAnEffectOutsideItThatOneOfItsPartsDependsOn()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, Named("Blue Are Red", Creatures & ObjectFilter.Is(ManaColor.Blue), Becomes(ManaColor.Red)));
        b.Add(b.Alice, Named("Red Elves Are Blue",
            Creatures & ObjectFilter.Is(ManaColor.Red) & ObjectFilter.Is(CardSubtype.Elf), Becomes(ManaColor.Blue)));
        b.Add(b.Alice, Named("Green Are Blue", Creatures & ObjectFilter.Is(ManaColor.Green), Becomes(ManaColor.Blue)));
        var blueElf = b.Add(b.Alice, Creature("Blue Elf", 1, 1, CardSubtype.Elf) with { Colors = [ManaColor.Blue] });
        var redElf = b.Add(b.Bob, Creature("Red Elf", 1, 1, CardSubtype.Elf) with { Colors = [ManaColor.Red] });
        var bears = b.Add(b.Alice, GrizzlyBears with { Colors = [ManaColor.Green] });

        var view = LayerEngine.Compute(b.State, b.Effects, out var work);

        view[bears].Colors.Should().BeEquivalentTo([ManaColor.Red], "it was blue when the loop's older effect applied");
        view[blueElf].Colors.Should().BeEquivalentTo([ManaColor.Blue]);
        view[redElf].Colors.Should().BeEquivalentTo([ManaColor.Blue]);
        work.Loops.Should().BeGreaterThan(0);
    }

    /// <summary>Two effects wait for the same third: when it has applied they apply in
    /// timestamp order relative to each other (CR 613.8b). Both "creatures are …" effects ask
    /// which permanents are creatures; the newest effect makes the land one.</summary>
    [Fact]
    public void Rule613_8b_TwoEffectsThatWaitForTheSameEffect_ApplyInTimestampOrder()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, Named("Creatures Are Only Goblins", Creatures,
            new LayerPart.Type(TypeChange.Remove(subtypes: [CardSubtype.Elf])), IsAlsoA(CardSubtype.Goblin)));
        b.Add(b.Alice, Named("Creatures Are Elves", Creatures, IsAlsoA(CardSubtype.Elf)));
        b.Add(b.Alice, Named("Lands Are Creatures", Lands, IsAlso(CardType.Creature)));
        var forest = b.Add(b.Alice, Basic(CardSubtype.Forest));

        var view = b.Compute();

        view[forest].Is(CardType.Creature).Should().BeTrue();
        view[forest].Subtypes.Should().BeEquivalentTo([CardSubtype.Forest, CardSubtype.Goblin, CardSubtype.Elf],
            "the older effect removed Elf before the newer one added it");
    }

    // ---- CR 613.8c: the order is worked out again after each effect ----

    /// <summary>An effect becomes dependent. Before anything applies, "creatures are Goblins"
    /// does not depend on "artifacts are creatures": there is no artifact for it to animate.
    /// Once the oldest effect has made the land an artifact it does, so it waits
    /// (CR 613.8c), and the land ends a Goblin.</summary>
    [Fact]
    public void Rule613_8c_AnEffectThatBecomesDependent_Waits()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, Named("Lands Are Artifacts", Lands, IsAlso(CardType.Artifact)));
        b.Add(b.Alice, Named("Creatures Are Goblins", Creatures, IsAlsoA(CardSubtype.Goblin)));
        b.Add(b.Alice, Named("Artifacts Are Creatures", Artifacts & !Creatures, IsAlso(CardType.Creature)));
        var forest = b.Add(b.Alice, Basic(CardSubtype.Forest));

        var view = b.Compute();

        view[forest].Types.Should().BeEquivalentTo([CardType.Land, CardType.Artifact, CardType.Creature]);
        view[forest].Subtypes.Should().Contain(CardSubtype.Goblin, "it was a creature when the Goblin effect applied (CR 613.8c)");
    }

    /// <summary>An effect becomes independent. "Blue creatures are also red" depends on the
    /// newest effect, "creatures are blue", while that one would make the Bears blue. Once the
    /// oldest effect has made them blue, the newest changes nothing the middle one asks about,
    /// so the middle one no longer waits (CR 613.8c): it applies in timestamp order and the
    /// newest then leaves the Bears blue only. Had it still waited, the Bears would be blue
    /// and red.</summary>
    [Fact]
    public void Rule613_8c_AnEffectThatBecomesIndependent_NoLongerWaits()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, Named("Creatures Are Also Blue", Creatures, new LayerPart.Color(ColorChange.Add(ManaColor.Blue))));
        b.Add(b.Alice, Named("Blue Are Also Red", Creatures & ObjectFilter.Is(ManaColor.Blue), new LayerPart.Color(ColorChange.Add(ManaColor.Red))));
        b.Add(b.Alice, Named("Creatures Are Blue", Creatures, Becomes(ManaColor.Blue)));
        var bears = b.Add(b.Alice, GrizzlyBears);

        b.Compute()[bears].Colors.Should().BeEquivalentTo([ManaColor.Blue]);
    }

    // ---- What is not a dependency ----

    /// <summary>"Loses all abilities" does the same thing whatever the object has: a grant
    /// that applies first changes the outcome, not what the removal does, so the removal does
    /// not depend on the grant and timestamp order holds (CR 613.7). The newer grant stays.</summary>
    [Fact]
    public void Rule613_8a_ARemovalDoesNotDependOnAGrant_TheNewerGrantStays()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, DressDown);
        var bears = b.Add(b.Alice, GrizzlyBears.WithAbilities(Keyword("Reach")));
        b.Add(b.Alice, GarruksUprising);

        b.Compute()[bears].Keywords.Should().BeEquivalentTo(["Trample"]);
    }

    /// <summary>Two anthems, a lord and a pump do not depend on one another: none changes
    /// which objects another applies to or by how much. The engine tries nothing where no
    /// effect reads what another's layer lets it change: power and toughness are not what makes
    /// a permanent a "creature you control".</summary>
    [Fact]
    public void EffectsThatDoNotReadWhatTheOthersChange_AreAppliedInTimestampOrder()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, AnthemOfChampions);
        b.Add(b.Alice, AnthemOfChampions);
        b.Add(b.Alice, LordOfAtlantis);
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        b.ResolveOn(b.Alice, drowner, Gets(2, 2));

        var view = LayerEngine.Compute(b.State, b.Effects, out var work);

        view[drowner].PowerToughness().Should().Be((7, 6));
        work.Dependencies.Should().Be(0);
        work.Pairs.Should().BeGreaterThan(0);
        work.TrialApplications.Should().Be(0);
    }

    // ---- The cost ----

    /// <summary>The bound the engine keeps on any board: choosing the next of n effects that
    /// do not depend on one another tries at most n - 1 of them, so a sublayer of n costs at
    /// most n(n - 1) / 2 trial applications (plan, risks: "quadratic in parts per layer").</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(12)]
    public void IndependentEffectsOfOneSublayer_CostAtMostOneTrialPerPair(int effects)
    {
        var b = new LayerBoard();
        // Each asks which permanents are Bears and changes subtypes, so each must be tried
        // against the others; none changes the answer.
        for (var i = 0; i < effects; i++)
            b.Add(b.Alice, Named($"Bears Are Type {i}", ObjectFilter.Is(CardSubtype.Bear), IsAlsoA((CardSubtype)(i + 1))));
        var bears = b.Add(b.Alice, GrizzlyBears);

        var view = LayerEngine.Compute(b.State, b.Effects, out var work);

        view[bears].Subtypes.Count.Should().BeGreaterThan(1);
        work.Dependencies.Should().Be(0);
        work.TrialApplications.Should().BeInRange(effects - 1, effects * (effects - 1) / 2);
    }

    /// <summary>One effect alone in its sublayer is tried against nothing.</summary>
    [Fact]
    public void ALoneEffect_IsNotTried()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, BloodMoon);
        b.Add(b.Alice, AnthemOfChampions);
        b.Add(b.Alice, GarruksUprising);
        b.Add(b.Alice, Mutavault);
        b.Add(b.Alice, GrizzlyBears);

        LayerEngine.Compute(b.State, b.Effects, out var work);

        work.TrialApplications.Should().Be(0);
    }

    // ---- Nothing declares a dependency ----

    /// <summary>No effect, part, selector or ability of the engine's data says what it depends
    /// on: dependency is the engine's finding (#4586; the legacy <c>ContinuousEffect.DependsOn</c>,
    /// which no class ever overrode, goes with the legacy service in step 6.15).</summary>
    [Fact]
    public void NoEffectDeclaresADependency()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var data = typeof(LayerEngine).Assembly.GetTypes()
            .Where(t => t.Namespace is "Majik.Core.Layers" or "Majik.Core.Layers.Legacy" || t == typeof(Selector) || t == typeof(ObjectFilter)
                        || typeof(Selector).IsAssignableFrom(t) || typeof(ObjectFilter).IsAssignableFrom(t))
            .Where(t => t != typeof(LayerEngine) && t.DeclaringType != typeof(LayerEngine) && t.DeclaringType?.DeclaringType != typeof(LayerEngine))
            .ToList();
        data.Should().Contain(typeof(ContinuousEffectDef)).And.Contain(typeof(LayerPart.Type)).And.Contain(typeof(ActiveEffect));

        data.SelectMany(t => t.GetMembers(all).Select(m => $"{t.Name}.{m.Name}"))
            .Where(m => m.Contains("Depend", StringComparison.OrdinalIgnoreCase))
            .Should().BeEmpty("dependency is computed by trial application, never declared (CR 613.8)");
    }
}
