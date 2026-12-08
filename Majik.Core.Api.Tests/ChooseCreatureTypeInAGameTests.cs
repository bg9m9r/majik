using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4142 — "As this enters, choose a creature type" (CR 614.12) is asked in a
/// real game, through the prompt every client sees.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // Plague Engineer (Yawgmoth, #3825). Alice chooses Elf: Bob's two Elves get
    // -1/-1 and die; Bob's Bears and Alice's own Elf are unchanged.
    [Fact]
    [Validates("Plague Engineer", 2)]
    [Validates("Plague Engineer", 3)]
    public async Task PlagueEngineer_AliceChoosesElf_OnlyTheOpponentsElvesGetMinusOne()
    {
        var alice = new Seat
        {
            Hand = ["Plague Engineer"], Battlefield = ["Llanowar Elves"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp], Picks = ["Elf"],
        };
        var bob = new Seat { Battlefield = ["Llanowar Elves", "Elvish Mystic", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var aliceElf = (Creature)t.Find(t.Alice, "Llanowar Elves", ZoneType.Battlefield)!;
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.Label?.Contains("choose a creature type") == true)
                lock (offered) offered.AddRange((p.ChoiceOptions ?? []).Select(o => o.Label));
        };

        await Play(t, alice, bob, 1, 0, new Step(true, "Plague Engineer", () => true));

        offered.Should().Contain(["Elf", "Human", "Bear"], "every creature type is offered (CR 205.3m)");
        offered.Should().Contain("Mole", "a type printed only on Badgermole Cub (#4128) is offered and carried by a card");
        var engineer = t.Find(t.Alice, "Plague Engineer", ZoneType.Battlefield)!;
        engineer.Should().NotBeNull();
        t.Facade.GetStateFor(t.Bob.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == engineer.InstanceId).ChosenCreatureType
            .Should().Be("Elf", "the chosen type is public, on the permanent's snapshot");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("Bob's 1/1 Elf got -1/-1");
        t.Find(t.Bob, "Elvish Mystic", ZoneType.Graveyard).Should().NotBeNull("and his other Elf");
        var bears = (Creature)t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        (bears.GetPower(), bears.GetToughness()).Should().Be((2, 2), "a Bear is not the chosen type");
        aliceElf.Zone.Should().Be(ZoneType.Battlefield, "Alice's own Elf is not an opponent's");
        (aliceElf.GetPower(), aliceElf.GetToughness()).Should().Be((1, 1));
    }

    // Control: Alice chooses Bear although Elf is Bob's most common type (the
    // bot's first pick), so her answer is what decides: the Bears becomes
    // 1/1, the Elves live.
    [Fact]
    [Validates("Plague Engineer", 2)]
    [Validates("Plague Engineer", 3)]
    public async Task PlagueEngineer_AliceChoosesBear_TheBearsShrinks_TheElvesLive()
    {
        var alice = new Seat { Hand = ["Plague Engineer"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp], Picks = ["Bear"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves", "Elvish Mystic", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = (Creature)t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        (int, int)? whileOn = null;
        t.Observe = p =>
        {
            if (whileOn is null && t.Find(t.Alice, "Plague Engineer", ZoneType.Battlefield) is not null)
                whileOn = (bears.GetPower(), bears.GetToughness());
        };

        await Play(t, alice, bob, 1, 0, new Step(true, "Plague Engineer", () => true));

        whileOn.Should().Be((1, 1), "the chosen type, an opponent's creature");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Battlefield).Should().NotBeNull("Elf was not chosen");
        t.Find(t.Bob, "Elvish Mystic", ZoneType.Battlefield).Should().NotBeNull();
    }

    // #4128 — Badgermole Cub is a Badger Mole: naming Mole shrinks it.
    [Fact]
    [Validates("Plague Engineer", 2)]
    [Validates("Plague Engineer", 3)]
    public async Task PlagueEngineer_AliceChoosesMole_BadgermoleCubShrinks()
    {
        var alice = new Seat { Hand = ["Plague Engineer"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp], Picks = ["Mole"] };
        var bob = new Seat { Battlefield = ["Badgermole Cub"] };
        var t = Build(alice, bob);
        var cub = (Creature)t.Find(t.Bob, "Badgermole Cub", ZoneType.Battlefield)!;
        (int, int)? whileOn = null;
        t.Observe = p =>
        {
            if (whileOn is null && t.Find(t.Alice, "Plague Engineer", ZoneType.Battlefield) is not null)
                whileOn = (cub.GetPower(), cub.GetToughness());
        };

        await Play(t, alice, bob, 1, 0, new Step(true, "Plague Engineer", () => true));

        cub.Subtypes.Should().BeEquivalentTo(new[] { CardSubtype.Badger, CardSubtype.Mole });
        whileOn.Should().Be((1, 1), "Mole was chosen and Badgermole Cub is a Mole");
    }

    // While it is on the battlefield only: when it leaves, the -1/-1 ends.
    [Fact]
    [Validates("Plague Engineer", 3)]
    public async Task PlagueEngineer_LeavesTheBattlefield_TheMinusOneEnds()
    {
        var alice = new Seat
        {
            Hand = ["Plague Engineer", "Lightning Bolt"], Picks = ["Bear"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Mountain],
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = (Creature)t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Plague Engineer", () => true),
            new Step(true, "Lightning Bolt", () => t.Find(t.Alice, "Plague Engineer", ZoneType.Battlefield) is not null) { Targets = ["Plague Engineer"] });

        t.Find(t.Alice, "Plague Engineer", ZoneType.Graveyard).Should().NotBeNull();
        (bears.GetPower(), bears.GetToughness()).Should().Be((2, 2), "the effect lasts only while Plague Engineer is on the battlefield");
    }
}

public partial class FactorySpellsInAGameTests
{
    // CR 614.12, 614.1c: Unearth's return now asks the controller as Plague
    // Engineer enters (#4710, step 8.5b). Alice names Elf, so Bob's 1/1 Elf
    // dies, the Bears is untouched, and no skipped choice is reported.
    [Fact]
    public async Task PlagueEngineer_ReturnedByUnearth_AsksTheController_AndTheChosenTypeShrinks()
    {
        var alice = new Seat { Hand = ["Unearth"], Graveyard = ["Plague Engineer"], Lands = [CardSubtype.Swamp], Picks = ["Elf"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var skipped = new List<string>();
        t.Facade.Zones.ChoiceReplacementSkipped += (card, r) => { lock (skipped) skipped.Add($"{card.Name}: {r.GetType().Name}"); };

        await Play(t, alice, bob, 1, 0, new Step(true, "Unearth", () => true) { Targets = ["Plague Engineer"] });

        var engineer = t.Find(t.Alice, "Plague Engineer", ZoneType.Battlefield)!;
        engineer.Should().NotBeNull("Unearth returned it");
        CreatureTypes.ChosenFor(engineer).Should().Be("Elf", "Alice was asked as it entered and named Elf");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("Bob's 1/1 Elf got -1/-1");
        var bears = (Creature)t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        (bears.GetPower(), bears.GetToughness()).Should().Be((2, 2));
        skipped.Should().NotContain("Plague Engineer: ChooseCreatureTypeReplacement");
    }
}

/// <summary>#4142 — CR 400.7: a flickered Plague Engineer is a new object and
/// never keeps the old object's type. The return from Ephemerate cannot ask
/// yet (#3860), so it has none: the Bears is 1/1 before the flicker and 2/2
/// after.</summary>
public sealed class PlagueEngineerFlickerInAGameTests
{
    [Fact]
    [Validates("Plague Engineer", 2)]
    public async Task PlagueEngineer_Flickered_TheNewObjectHasNotTheOldType()
    {
        var t = Majik.Core.Api.Tests.DeckCardBehaviour.LiveTable.Create(
            new Majik.Core.Api.Tests.DeckCardBehaviour.Seat(Hand: ["Plague Engineer", "Ephemerate"],
                Battlefield: ["Swamp", "Swamp", "Swamp", "Plains"]),
            new Majik.Core.Api.Tests.DeckCardBehaviour.Seat(Battlefield: ["Grizzly Bears"]));
        t.PreferNames.Add("Bear");
        var bears = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        (int, int)? beforeFlicker = null;
        string? chosenBefore = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0) { step++; return Majik.Core.Api.Tests.DeckCardBehaviour.LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Plague Engineer")); }
            if (step == 1)
            {
                step++;
                var pe = t.In(t.Alice, ZoneType.Battlefield, "Plague Engineer");
                beforeFlicker = (bears.GetPower(), bears.GetToughness());
                chosenBefore = CreatureTypes.ChosenFor(pe);
                t.PreferTargets.Add(pe.InstanceId);
                return Majik.Core.Api.Tests.DeckCardBehaviour.LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate"));
            }
            return null;
        });

        chosenBefore.Should().Be("Bear");
        beforeFlicker.Should().Be((1, 1), "Bear was chosen for the first object");
        var engineer = t.In(t.Alice, ZoneType.Battlefield, "Plague Engineer");
        CreatureTypes.ChosenFor(engineer).Should().BeNull("the returned object is new (CR 400.7) and was not asked (#3860)");
        (bears.GetPower(), bears.GetToughness()).Should().Be((2, 2), "the old object's type does not carry over");
        t.ChoiceSkips.Should().Contain("Plague Engineer: ChooseCreatureTypeReplacement", "the skipped choice is reported");
    }
}

