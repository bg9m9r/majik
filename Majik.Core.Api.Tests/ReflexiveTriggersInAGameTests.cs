using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3907 — CR 603.12, reflexive triggers, in real games with the cards cast.
/// Grist, the Hunger Tide's −2 reads "You may sacrifice a creature. When you
/// do, destroy target creature or planeswalker." The −2 targets nothing; its
/// controller is asked whether to sacrifice as it resolves, and only then
/// does "destroy target creature or planeswalker" trigger, as its own ability
/// on the stack: its target is chosen after the sacrifice, the opponent may
/// respond to it, and it does nothing if its target has gone (CR 608.2b).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private const string GristSacrificeQuestion = "Sacrifice a creature?";

    private static Seat GristSeat(string[] battlefield, string[]? no = null) => new()
    {
        Hand = ["Grist, the Hunger Tide"], Battlefield = battlefield,
        Lands = [CardSubtype.Swamp, CardSubtype.Forest, CardSubtype.Forest], No = no ?? [],
    };

    private static Step[] CastGristAndMinusTwo(params string[] targets) =>
    [
        new Step(true, "Grist, the Hunger Tide", () => true),
        new Step(true, "Grist, the Hunger Tide", () => true)
        { Activate = true, Loyalty = true, Ability = 1, From = ZoneType.Battlefield, Targets = targets },
    ];

    private static int GristLoyalty(Table t) =>
        ((Planeswalker)t.Find(t.Alice, "Grist, the Hunger Tide", ZoneType.Battlefield)!).Loyalty;

    [Fact]
    [Validates("Grist, the Hunger Tide", 3)]
    public async Task Grist_MinusTwo_Declined_SacrificesAndDestroysNothing()
    {
        var alice = GristSeat(["Memnite"], [GristSacrificeQuestion]);
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var asked = new List<string>();
        t.Observe = p => { if (p.PlayerId == t.Alice.Id && p.ChoiceView?.Kind == "YesNo") lock (asked) asked.Add(p.Label ?? ""); };

        await Play(t, alice, bob, 1, 0, CastGristAndMinusTwo());

        asked.Should().Contain(q => q.Contains(GristSacrificeQuestion), "\"you may\" is asked as the −2 resolves");
        t.Kinds.Should().NotContain("A:ChooseTargetsCommand", "declined, so nothing triggered and no target was asked");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull("Alice declined the sacrifice");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("no sacrifice, so nothing triggered");
        GristLoyalty(t).Should().Be(1, "CR 606.4 — the −2 is a cost, paid whether or not Alice sacrifices");
    }

    [Fact]
    [Validates("Grist, the Hunger Tide", 3)]
    public async Task Grist_MinusTwo_SacrificeThenDestroyTargetCreature()
    {
        var alice = GristSeat(["Memnite"]);
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Llanowar Elves"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, CastGristAndMinusTwo("Llanowar Elves"));

        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("Alice sacrificed Memnite");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("the reflexive trigger destroyed its target");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("Grizzly Bears was not targeted");
        GristLoyalty(t).Should().Be(1);
    }

    [Fact]
    [Validates("Grist, the Hunger Tide", 3)]
    public async Task Grist_MinusTwo_SacrificeThenDestroyTargetPlaneswalker()
    {
        var alice = GristSeat(["Memnite"]);
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Liliana of the Veil"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, CastGristAndMinusTwo("Liliana of the Veil"));

        t.Find(t.Bob, "Liliana of the Veil", ZoneType.Graveyard).Should().NotBeNull("a planeswalker is a legal target");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull();
    }

    // The target is chosen after the sacrifice: the creature Alice sacrificed
    // is already in her graveyard and is not offered.
    [Fact]
    [Validates("Grist, the Hunger Tide", 3)]
    public async Task Grist_MinusTwo_TheSacrificedCreatureIsNotOffered()
    {
        var alice = GristSeat(["Memnite"]);
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        var act = () => Play(t, alice, bob, 1, 0, CastGristAndMinusTwo("Memnite"));

        (await act.Should().ThrowAsync<Exception>()).Which.Message.Should().Contain("target Memnite is not offered");
    }

    // The trigger is on the stack and Bob gets priority with it there: he
    // Bolts the target in response, and the trigger does nothing (CR 608.2b).
    // The sacrifice still happened.
    [Fact]
    [Validates("Grist, the Hunger Tide", 3)]
    public async Task Grist_MinusTwo_BobKillsTheTargetInResponse_TheTriggerDoesNothing()
    {
        var alice = GristSeat(["Memnite"]);
        var bob = new Seat { Hand = ["Lightning Bolt"], Battlefield = ["Grizzly Bears", "Llanowar Elves"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, bob);

        var steps = CastGristAndMinusTwo("Grizzly Bears").Append(
            new Step(false, "Lightning Bolt", () =>
                t.Find(t.Alice, "Memnite", ZoneType.Graveyard) is not null
                && t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield) is not null)
            { Targets = ["Grizzly Bears"] }).ToArray();
        var done = await Play(t, alice, bob, 1, 0, steps);

        done.Should().Contain(steps[2], "Bob had priority with the reflexive trigger on the stack");
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("Bob's Bolt killed it");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Battlefield).Should().NotBeNull("the trigger's only target was gone, so it did nothing");
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("the sacrifice happened");
        GristLoyalty(t).Should().Be(1);
    }

    // The sacrificed creature's own dies trigger and the reflexive trigger
    // wait together and Alice orders them (CR 603.3b): Zulaport Cutthroat
    // dying drains Bob and the trigger destroys Bob's creature.
    [Fact]
    public async Task Grist_MinusTwo_TheDiesTriggerAndTheReflexiveTriggerAreOrderedByAlice()
    {
        var alice = GristSeat(["Zulaport Cutthroat"]);
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, CastGristAndMinusTwo("Grizzly Bears"));

        t.Kinds.Should().Contain("A:OrderTriggersCommand", "two of Alice's triggers waited together, and she orders them");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Bob.LifeTotal.Should().Be(19, "Zulaport Cutthroat's dies trigger");
        t.Alice.LifeTotal.Should().Be(21);
    }

    // Agatha's Soul Cauldron: "{T}: Exile target card from a graveyard. When
    // a creature card is exiled this way, put a +1/+1 counter on target
    // creature you control." With Memnite, the trigger's target is asked
    // after the exile and gets the counter.
    [Fact]
    public async Task AgathasSoulCauldron_ExilesACreatureCard_ThenTheTriggerPutsACounterOnTheTarget()
    {
        var alice = new Seat { Battlefield = ["Agatha's Soul Cauldron", "Memnite"] };
        var bob = new Seat { Graveyard = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bobSaw = StacksBobHadPriorityOver(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Agatha's Soul Cauldron", () => true)
            { Activate = true, From = ZoneType.Battlefield, Targets = ["Grizzly Bears", "Memnite"] });

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull();
        t.Kinds.Count(k => k == "A:ChooseTargetsCommand").Should().Be(2, "the {T} ability's target, then the reflexive trigger's");
        ((Permanent)t.Find(t.Alice, "Memnite", ZoneType.Battlefield)!).Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(1);
        bobSaw.Should().Contain(s => s.Contains(CauldronTrigger), "the trigger went on the stack and Bob had priority with it there (CR 603.3, 117.3b)");
    }

    /// <summary>The Cauldron's reflexive trigger as the stack shows it.</summary>
    private const string CauldronTrigger = "Agatha's Soul Cauldron trigger";

    /// <summary>The stack's objects (descriptions) each time Bob was given
    /// priority.</summary>
    private static List<string> StacksBobHadPriorityOver(Table t)
    {
        var seen = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Bob.Id || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return;
            var stack = t.Facade.GetState().Stack;
            lock (seen) seen.AddRange(stack.Select(s => s.Description));
        };
        return seen;
    }

    // CR 603.3d — with no creature to put the counter on, the trigger has no
    // legal target and is not put on the stack: no target is asked, nothing of
    // it is ever on the stack, and Bob is never given priority over it. The
    // exile still happened.
    [Fact]
    public async Task AgathasSoulCauldron_WithNoCreatureToTarget_TheTriggerIsRemoved_ButTheCardIsExiled()
    {
        var alice = new Seat { Battlefield = ["Agatha's Soul Cauldron"] };
        var bob = new Seat { Graveyard = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bobSaw = StacksBobHadPriorityOver(t);
        var stacked = new List<string>();
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.StackObjectAddedEvent>(e =>
        {
            if (e.StackObject is Majik.Core.Abilities.ITriggeredAbility { Source: ICard source })
                lock (stacked) stacked.Add(source.Name + " trigger");
        });

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Agatha's Soul Cauldron", () => true)
            { Activate = true, From = ZoneType.Battlefield, Targets = ["Grizzly Bears"] });

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull("the exile happened");
        t.Kinds.Count(k => k == "A:ChooseTargetsCommand").Should().Be(1, "only the {T} ability's target; the trigger had none to choose");
        stacked.Should().NotContain(s => s.Contains(CauldronTrigger), "a trigger with no legal target is not put on the stack (CR 603.3d)");
        bobSaw.Should().NotContain(s => s.Contains(CauldronTrigger), "so Bob is never given priority with it there");
        bobSaw.Should().NotBeEmpty("Bob did have priority over the {T} ability itself");
    }

    // CR 608.2b — the trigger's only target is gone when it resolves: it does
    // nothing at all, including its part that needs no target ("and you gain
    // 3 life").
    [Fact]
    public async Task Sorin_PlusOne_BobBouncesTheTargetInResponse_NoDamageAndNoLife()
    {
        var alice = new Seat
        {
            Hand = ["Sorin, Imperious Bloodlord"], Battlefield = ["Vampire Nighthawk"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
        };
        var bob = new Seat { Hand = ["Unsummon"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Island] };
        var t = Build(alice, bob);

        var steps = new[]
        {
            new Step(true, "Sorin, Imperious Bloodlord", () => true),
            new Step(true, "Sorin, Imperious Bloodlord", () => true)
            { Activate = true, Loyalty = true, Ability = 1, From = ZoneType.Battlefield, Targets = ["Grizzly Bears"] },
            new Step(false, "Unsummon", () =>
                t.Find(t.Alice, "Vampire Nighthawk", ZoneType.Graveyard) is not null
                && t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield) is not null)
            { Targets = ["Grizzly Bears"] },
        };
        var done = await Play(t, alice, bob, 1, 0, steps);

        done.Should().Contain(steps[2], "Bob had priority with the reflexive trigger on the stack");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Hand).Should().NotBeNull("Bob returned his creature to his hand");
        t.Find(t.Alice, "Vampire Nighthawk", ZoneType.Graveyard).Should().NotBeNull("the sacrifice happened");
        t.Alice.LifeTotal.Should().Be(20, "its only target was gone, so the trigger did nothing: no life gained (CR 608.2b)");
        t.Bob.LifeTotal.Should().Be(20);
        ((Planeswalker)t.Find(t.Alice, "Sorin, Imperious Bloodlord", ZoneType.Battlefield)!).Loyalty.Should().Be(5);
    }
    // Sorin, Imperious Bloodlord's second +1: "You may sacrifice a Vampire.
    // When you do, Sorin deals 3 damage to any target and you gain 3 life."
    [Fact]
    public async Task Sorin_PlusOne_SacrificeAVampire_ThenThreeDamageToTheTargetAndThreeLife()
    {
        var alice = new Seat
        {
            Hand = ["Sorin, Imperious Bloodlord"], Battlefield = ["Vampire Nighthawk"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sorin, Imperious Bloodlord", () => true),
            new Step(true, "Sorin, Imperious Bloodlord", () => true)
            { Activate = true, Loyalty = true, Ability = 1, From = ZoneType.Battlefield, Targets = ["Grizzly Bears"] });

        t.Find(t.Alice, "Vampire Nighthawk", ZoneType.Graveyard).Should().NotBeNull("Alice sacrificed her Vampire");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("3 damage to the target");
        t.Alice.LifeTotal.Should().Be(23, "and she gains 3 life");
        ((Planeswalker)t.Find(t.Alice, "Sorin, Imperious Bloodlord", ZoneType.Battlefield)!).Loyalty.Should().Be(5);
    }
}
