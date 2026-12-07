using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4160 — every card that says "As this enters, choose a creature type" asks
/// its controller in a real game (CR 614.12) and its abilities use the answer.
/// Each test picks a type other than the bot's first choice where it can, and
/// has a control: a creature or spell of another type is not affected.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static string? ChosenOnSnapshot(Table t, ICard card) =>
        t.Facade.GetStateFor(t.Bob.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == card.InstanceId).ChosenCreatureType;

    private static IReadOnlyList<string> SubtypesOnSnapshot(Table t, ICard card) =>
        t.Facade.GetStateFor(t.Bob.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == card.InstanceId).Subtypes ?? [];

    private static CardSubtype[] Forests(int n) => Enumerable.Repeat(CardSubtype.Forest, n).ToArray();

    // Metallic Mimic: it is a Bear too, and a Bear entering under Alice's
    // control gets an additional +1/+1 counter; an Elf does not.
    [Fact]
    public async Task MetallicMimic_ChoosesBear_ItIsABear_AndTheNextBearEntersWithACounter_AnElfDoesNot()
    {
        var alice = new Seat { Hand = ["Metallic Mimic", "Grizzly Bears", "Llanowar Elves"], Lands = Forests(6), Picks = ["Bear"] };
        var t = Build(alice, new Seat());
        bool MimicOut() => t.Find(t.Alice, "Metallic Mimic", ZoneType.Battlefield) is not null;

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Metallic Mimic", () => true),
            new Step(true, "Grizzly Bears", MimicOut),
            new Step(true, "Llanowar Elves", MimicOut));

        var mimic = (Creature)t.Find(t.Alice, "Metallic Mimic", ZoneType.Battlefield)!;
        ChosenOnSnapshot(t, mimic).Should().Be("Bear", "the chosen type is public");
        SubtypesOnSnapshot(t, mimic).Should().Contain("Bear", "CR 613.1d: it is the chosen type in addition to its other types");
        SubtypesOnSnapshot(t, mimic).Should().Contain("Shapeshifter");
        var bears = (Creature)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "CR 614.1c: a Bear enters with an additional +1/+1 counter");
        var elf = (Creature)t.Find(t.Alice, "Llanowar Elves", ZoneType.Battlefield)!;
        elf.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "an Elf is not the chosen type");
    }

    // Adaptive Automaton: it is an Elf, and Alice's other Elves get +1/+1;
    // Bob's Elf and Alice's Bear do not.
    [Fact]
    public async Task AdaptiveAutomaton_ChoosesElf_AlicesOtherElvesGetPlusOne_NotBobsNorItself()
    {
        var alice = new Seat { Hand = ["Adaptive Automaton"], Battlefield = ["Llanowar Elves", "Grizzly Bears"], Lands = Forests(3), Picks = ["Elf"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Adaptive Automaton", () => true));

        var automaton = (Creature)t.Find(t.Alice, "Adaptive Automaton", ZoneType.Battlefield)!;
        ChosenOnSnapshot(t, automaton).Should().Be("Elf");
        SubtypesOnSnapshot(t, automaton).Should().Contain(["Elf", "Construct"], "it is the chosen type in addition to Construct");
        (automaton.GetPower(), automaton.GetToughness()).Should().Be((2, 2), "\"other\" creatures: not itself");
        var aliceElf = (Creature)t.Find(t.Alice, "Llanowar Elves", ZoneType.Battlefield)!;
        (aliceElf.GetPower(), aliceElf.GetToughness()).Should().Be((2, 2));
        var bobElf = (Creature)t.Find(t.Bob, "Llanowar Elves", ZoneType.Battlefield)!;
        (bobElf.GetPower(), bobElf.GetToughness()).Should().Be((1, 1), "creatures you control only");
        var bear = (Creature)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        (bear.GetPower(), bear.GetToughness()).Should().Be((2, 2), "a Bear is not the chosen type");
    }

    // Patchwork Banner: Alice's Bears get +1/+1, her Elf does not.
    [Fact]
    public async Task PatchworkBanner_ChoosesBear_AlicesBearsGetPlusOne_HerElfDoesNot()
    {
        var alice = new Seat { Hand = ["Patchwork Banner"], Battlefield = ["Grizzly Bears", "Llanowar Elves"], Lands = Forests(3), Picks = ["Bear"] };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Patchwork Banner", () => true));

        ChosenOnSnapshot(t, t.Find(t.Alice, "Patchwork Banner", ZoneType.Battlefield)!).Should().Be("Bear");
        var bear = (Creature)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        (bear.GetPower(), bear.GetToughness()).Should().Be((3, 3));
        var elf = (Creature)t.Find(t.Alice, "Llanowar Elves", ZoneType.Battlefield)!;
        (elf.GetPower(), elf.GetToughness()).Should().Be((1, 1));
    }

    // Banner of Kinship: two Bears under Alice's control as it enters → two
    // fellowship counters; Bears get +2/+2, the Elf nothing.
    [Fact]
    public async Task BannerOfKinship_ChoosesBear_EntersWithACounterPerBear_BearsGetThatMuch_TheElfNothing()
    {
        var alice = new Seat
        {
            Hand = ["Banner of Kinship"], Battlefield = ["Grizzly Bears", "Grizzly Bears", "Llanowar Elves"],
            Lands = Forests(5), Picks = ["Bear"],
        };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Banner of Kinship", () => true));

        var banner = (Permanent)t.Find(t.Alice, "Banner of Kinship", ZoneType.Battlefield)!;
        ChosenOnSnapshot(t, banner).Should().Be("Bear");
        banner.Counters.Count(CounterType.Fellowship).Should().Be(2, "CR 614.1c: one for each Bear Alice controls as it enters");
        t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Grizzly Bears").Cast<Creature>()
            .Select(c => (c.GetPower(), c.GetToughness())).Should().AllBeEquivalentTo((4, 4));
        var elf = (Creature)t.Find(t.Alice, "Llanowar Elves", ZoneType.Battlefield)!;
        (elf.GetPower(), elf.GetToughness()).Should().Be((1, 1));
    }

    /// <summary>The cards Alice may cast at her first main-phase prompt after
    /// <paramref name="source"/> is on the battlefield with nothing on the stack.</summary>
    private static Func<IReadOnlyList<Guid>?> CastableAfter(Table t, string source)
    {
        IReadOnlyList<Guid>? castable = null;
        var observe = t.Observe;
        t.Observe = p =>
        {
            observe?.Invoke(p);
            if (castable is null && p.PlayerId == t.Alice.Id && p.LegalActions is { } legal
                && t.Find(t.Alice, source, ZoneType.Battlefield) is not null && t.Facade.GetStateFor(t.Alice.Id)!.Stack.Count == 0)
                castable = legal.CastableCardIds.ToList();
        };
        return () => castable;
    }

    // Pillar of Origins: its one mana is the only green Alice has. Bear chosen:
    // Grizzly Bears can be cast, Tarmogoyf (a Lhurgoyf) cannot.
    [Fact]
    public async Task PillarOfOrigins_ChoosesBear_ItsManaCastsABear_NotACreatureOfAnotherType()
    {
        var alice = new Seat
        {
            Hand = ["Pillar of Origins", "Grizzly Bears", "Tarmogoyf"],
            Lands = [CardSubtype.Plains, CardSubtype.Plains, CardSubtype.Plains], Picks = ["Bear"],
        };
        var t = Build(alice, new Seat());
        var castable = CastableAfter(t, "Pillar of Origins");

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Pillar of Origins", () => true));

        ChosenOnSnapshot(t, t.Find(t.Alice, "Pillar of Origins", ZoneType.Battlefield)!).Should().Be("Bear");
        castable().Should().NotBeNull();
        castable()!.Should().Contain(t.Find(t.Alice, "Grizzly Bears", ZoneType.Hand)!.InstanceId, "CR 106.4: a Bear creature spell");
        castable()!.Should().NotContain(t.Find(t.Alice, "Tarmogoyf", ZoneType.Hand)!.InstanceId, "not a creature spell of the chosen type");
    }

    [Theory]
    [InlineData("Unclaimed Territory")]
    [InlineData("Secluded Courtyard")]
    public async Task ARestrictedLand_ChoosesBear_ItsColoredManaCastsABear_NotACreatureOfAnotherType(string land)
    {
        var alice = new Seat { Hand = [land, "Grizzly Bears", "Tarmogoyf"], Lands = [CardSubtype.Plains], Picks = ["Bear"] };
        var t = Build(alice, new Seat());
        var castable = CastableAfter(t, land);

        await Play(t, alice, new Seat(), 1, 0, new Step(true, land, () => true) { PlayLand = true });

        ChosenOnSnapshot(t, t.Find(t.Alice, land, ZoneType.Battlefield)!).Should().Be("Bear");
        castable().Should().NotBeNull();
        castable()!.Should().Contain(t.Find(t.Alice, "Grizzly Bears", ZoneType.Hand)!.InstanceId);
        castable()!.Should().NotContain(t.Find(t.Alice, "Tarmogoyf", ZoneType.Hand)!.InstanceId);
    }

    // Three Tree City: {2}, {T}: green mana for each Bear Alice controls — two
    // Bears, not her Elf.
    [Fact]
    public async Task ThreeTreeCity_ChoosesBear_AddsOneManaPerBear_NotForTheElf()
    {
        var alice = new Seat
        {
            Hand = ["Three Tree City"], Battlefield = ["Grizzly Bears", "Grizzly Bears", "Llanowar Elves"],
            Lands = [CardSubtype.Plains, CardSubtype.Island], Picks = ["Bear"],
        };
        var t = Build(alice, new Seat());
        var city = t.Find(t.Alice, "Three Tree City", ZoneType.Hand)!;
        int? green = null;
        t.Observe = p =>
        {
            if (green is null && city.Zone == ZoneType.Battlefield && ((Permanent)city).IsTapped) green = t.Alice.ManaPool.Green;
        };
        bool Tapped(string name) => t.Alice.Zones.Battlefield.GetCards().Any(c => c.Name == name && ((Permanent)c).IsTapped);

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Three Tree City", () => true) { PlayLand = true },
            new Step(true, "Plains", () => city.Zone == ZoneType.Battlefield) { From = ZoneType.Battlefield, ManaColor = "W" },
            new Step(true, "Island", () => Tapped("Plains")) { From = ZoneType.Battlefield, ManaColor = "U" },
            new Step(true, "Three Tree City", () => Tapped("Plains") && Tapped("Island")) { From = ZoneType.Battlefield, ManaColor = "G" });

        ChosenOnSnapshot(t, city).Should().Be("Bear");
        green.Should().Be(2, "one for each Bear Alice controls, not the Elf");
    }
}
