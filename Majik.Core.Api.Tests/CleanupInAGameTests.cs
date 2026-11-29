using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 514.1 / CR 402.2 — the cleanup step's discard to maximum hand size, and
/// CR 514.2 — "this turn" replacement effects ending at cleanup, in real games
/// through <see cref="GameFacade"/> with two remote seats.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static List<string> Discards(Table t)
    {
        var list = new List<string>();
        t.Facade.EventBus.Subscribe<DiscardedEvent>(e => { lock (list) list.Add($"{(ReferenceEquals(e.Player, t.Alice) ? "A" : "B")}:{e.Card.Name}"); });
        return list;
    }

    [Fact]
    public async Task Cleanup_ASeatWithNineCards_IsAskedToDiscardTwo_AndTheChosenTwoAreDiscarded()
    {
        // Seven drawn plus two placed: nine cards in hand at Alice's cleanup.
        var alice = new Seat { Hand = ["Grizzly Bears", "Lightning Bolt"], Discard = ["Grizzly Bears", "Lightning Bolt"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var discards = Discards(t);
        (int Min, int Max, int Candidates)? asked = null;
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ChoiceView is { } v && p.Label?.StartsWith("Discard") == true)
                asked = (v.Min, v.Max, p.Candidates?.Count ?? 0);
        };

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0);

        asked.Should().Be((2, 2, 9), "CR 514.1 — the active player chooses exactly the excess from their hand");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(7);
        discards.Should().BeEquivalentTo(new[] { "A:Grizzly Bears", "A:Lightning Bolt" },
            "the cleanup discard goes through the discard funnel, so a DiscardedEvent fires per card");
    }

    [Fact]
    public async Task Cleanup_AfterSeaGateRestoration_NothingIsDiscarded()
    {
        var alice = new Seat { Hand = ["Sea Gate Restoration"], Lands = Lands(CardSubtype.Island, 7) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var discards = Discards(t);

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Sea Gate Restoration", () => true) { Expected = false });

        t.Cast.Should().Contain(c => c.StartsWith("Sea Gate Restoration"));
        t.Alice.HasNoMaximumHandSizeForRestOfGame.Should().BeTrue("CR 402.2 — for the rest of the game");
        t.Alice.Zones.Hand.GetCards().Count().Should().BeGreaterThan(7);
        discards.Should().BeEmpty("Alice has no maximum hand size, so the cleanup step discards nothing");
    }

    [Fact]
    public async Task Cleanup_WithReliquaryTower_NothingIsDiscarded()
    {
        var alice = new Seat { Hand = ["Grizzly Bears", "Lightning Bolt"], Battlefield = ["Reliquary Tower"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var discards = Discards(t);

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0);

        t.Alice.Zones.Hand.GetCards().Should().HaveCount(9);
        discards.Should().BeEmpty("CR 402.2 — Reliquary Tower's controller has no maximum hand size");
        t.Prompts.Should().NotContain(p => p.StartsWith("A:ChoiceCommand"), "no discard is asked for");
    }

    [Fact]
    public async Task Cleanup_ReliquaryTowerOnlyCountsForItsController()
    {
        // Bob's Tower does not lift Alice's maximum hand size.
        var alice = new Seat { Hand = ["Grizzly Bears", "Lightning Bolt"], Discard = ["Grizzly Bears", "Lightning Bolt"] };
        var bob = new Seat { Battlefield = ["Reliquary Tower"] };
        var t = Build(alice, bob);
        var discards = Discards(t);

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0);

        discards.Should().HaveCount(2);
    }

    [Fact]
    public async Task Cleanup_ADiscardTrigger_GivesPriority_ThenAnotherCleanupStepFollows()
    {
        // CR 514.3a — the cleanup discard triggers Flameblade Adept ("whenever
        // you discard a card, +1/+0 until end of turn"): players get priority
        // in the cleanup step, the triggers resolve, and another cleanup step
        // follows.
        var alice = new Seat
        {
            // Seven drawn plus three placed; the Adept is cast, so nine at cleanup.
            Hand = ["Grizzly Bears", "Lightning Bolt", "Flameblade Adept"],
            Discard = ["Grizzly Bears", "Lightning Bolt"],
            Lands = Lands(CardSubtype.Mountain, 1),
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var discards = Discards(t);
        var adept = t.Find(t.Alice, "Flameblade Adept", ZoneType.Hand)!;
        var cleanupSteps = 0;
        var resolvedInCleanup = new List<string>();
        var cleanupPriority = 0;
        var inCleanup = false;
        t.Facade.EventBus.Subscribe<StepStartedEvent>(e =>
        {
            inCleanup = e.StepType == Majik.Core.StateMachine.StepStateType.Cleanup;
            if (inCleanup && ReferenceEquals(e.Player, t.Alice)) cleanupSteps++;
        });
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.StackObjectResolvedEvent>(e =>
        {
            if (inCleanup) lock (resolvedInCleanup) resolvedInCleanup.Add(e.StackObject.GetType().Name);
        });
        t.Observe = p =>
        {
            if (inCleanup && p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) cleanupPriority++;
        };

        // Cast, so the Adept enters the battlefield the ordinary way.
        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Flameblade Adept", () => true));

        t.Cast.Should().Contain("Flameblade Adept");
        discards.Should().HaveCount(2);
        cleanupPriority.Should().BeGreaterThan(0, "CR 514.3a — the waiting triggers give players priority in the cleanup step");
        resolvedInCleanup.Should().HaveCount(2, "each discard triggers the Adept once and both resolve in the cleanup step");
        cleanupSteps.Should().Be(2, "CR 514.3a — after that priority round, another cleanup step follows (and nothing more happens in it)");
        adept.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task ThisTurnReplacement_SpikefieldHazard_EndsAtCleanup_SoALaterDeathIsNotAnExile()
    {
        // CR 514.2 — "if a permanent dealt damage this way would die this turn,
        // exile it instead" lasts this turn only. The Bears survive Spikefield
        // Hazard on turn 1 and die to Lightning Bolt on turn 3: graveyard.
        var alice = new Seat
        {
            // The Bolt is drawn on turn 3, so no hand ever exceeds seven and
            // the cleanup discard plays no part.
            Hand = ["Spikefield Hazard"],
            LibraryTop = ["Lightning Bolt"],
            Lands = Lands(CardSubtype.Mountain, 1),
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var turn3 = false;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => { if (e.TurnNumber >= 3) turn3 = true; });

        await Play(t, alice, bob, maxTurns: 3, firstSlot: 0,
            new Step(true, "Spikefield Hazard", () => true) { Targets = ["Grizzly Bears"], Expected = false },
            new Step(true, "Lightning Bolt", () => turn3) { Targets = ["Grizzly Bears"] });

        t.Cast.Should().Contain(c => c.StartsWith("Spikefield Hazard"));
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull(
            "the exile-instead replacement ended with turn 1");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().BeNull();
    }
}
