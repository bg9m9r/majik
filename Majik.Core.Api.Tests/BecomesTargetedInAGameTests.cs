using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Stack;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5300 — real games through <see cref="GameFacade"/>. A triggered ability's
/// targets become targeted as it is put on the stack (CR 603.3d, 601.2c), so
/// ward (CR 702.21a), "becomes the target of" (CR 603.2e) and valiant trigger
/// on it as they do on a spell. And what that triggers, and what a resolution's
/// state-based actions make trigger, is on the stack before any player gets
/// priority (CR 117.5, 603.3b, 704.3): every priority prompt is checked for a
/// stack that is still waiting for a trigger.
/// </summary>
public class BecomesTargetedInAGameTests
{
    private static string[] Lands(string land, int count) => Enumerable.Repeat(land, count).ToArray();

    /// <summary>The stack, bottom to top, at every priority prompt of the game.</summary>
    private static List<string[]> StacksAtPriority(LiveTable t)
    {
        var seen = new List<string[]>();
        t.Observe = p =>
        {
            if (!p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return;
            var names = t.Facade.LiveStack.GetAll().Select(Name).ToArray();
            lock (seen) seen.Add(names);
        };
        return seen;
    }

    private static string Name(IStackObject o) => o switch
    {
        Majik.Core.Spells.Spell s => s.Card.Name,
        TriggeredAbility a => $"{(a.Source as ICard)?.Name} trigger",
        _ => o.GetType().Name,
    };

    [Fact]
    public async Task ChupacabrasTrigger_TargetingTolarianTerror_TriggersWard_AndIsCounteredWhenTwoIsNotPaid()
    {
        // Four Swamps: all of them pay for Ravenous Chupacabra, none is left for ward.
        var t = LiveTable.Create(
            new Seat(Hand: ["Ravenous Chupacabra"], Battlefield: Lands("Swamp", 4)),
            new Seat(Battlefield: ["Tolarian Terror"]));
        var chupacabra = t.In(t.Alice, ZoneType.Hand, "Ravenous Chupacabra");
        var terror = t.In(t.Bob, ZoneType.Battlefield, "Tolarian Terror");
        t.PreferTargets.Add(terror.InstanceId);
        var stacks = StacksAtPriority(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(chupacabra)));

        t.Problems.Should().BeEmpty();
        stacks.Should().Contain(s => s.SequenceEqual(new[] { "Ravenous Chupacabra trigger", "Tolarian Terror trigger" }),
            "CR 603.3d, 702.21a — the trigger's target became targeted, so ward triggered and went on above it");
        stacks.Should().NotContain(s => s.SequenceEqual(new[] { "Ravenous Chupacabra trigger" }),
            "CR 117.5 — nobody gets priority while ward waits to go on the stack");
        terror.Zone.Should().Be(ZoneType.Battlefield, "ward countered the trigger: Alice had no mana left for {2}");
    }

    [Fact]
    public async Task ChupacabrasTrigger_TargetingTolarianTerror_ResolvesWhenTwoIsPaid()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ravenous Chupacabra"], Battlefield: Lands("Swamp", 6)),
            new Seat(Battlefield: ["Tolarian Terror"]));
        var chupacabra = t.In(t.Alice, ZoneType.Hand, "Ravenous Chupacabra");
        var terror = t.In(t.Bob, ZoneType.Battlefield, "Tolarian Terror");
        t.PreferTargets.Add(terror.InstanceId);
        var stacks = StacksAtPriority(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(chupacabra)));

        t.Problems.Should().BeEmpty();
        stacks.Should().Contain(s => s.SequenceEqual(new[] { "Ravenous Chupacabra trigger", "Tolarian Terror trigger" }));
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Swamp" && ((Permanent)c).IsTapped).Should().Be(6,
            "four Swamps paid for Ravenous Chupacabra and two for ward");
        terror.Zone.Should().Be(ZoneType.Graveyard, "Alice paid {2}, so the trigger resolved and destroyed it");
    }

    /// <summary>The stack at every priority prompt, with where
    /// <paramref name="card"/> was at that moment.</summary>
    private static List<(string[] Stack, ZoneType Zone)> StacksAtPriority(LiveTable t, ICard card)
    {
        var seen = new List<(string[], ZoneType)>();
        t.Observe = p =>
        {
            if (!p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return;
            var names = t.Facade.LiveStack.GetAll().Select(Name).ToArray();
            lock (seen) seen.Add((names, card.Zone));
        };
        return seen;
    }

    [Fact]
    public async Task ATriggerTargetingPhantasmalBear_MakesItsBecomesTheTargetTriggerFire()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ravenous Chupacabra"], Battlefield: Lands("Swamp", 4)),
            new Seat(Battlefield: ["Phantasmal Bear"]));
        var chupacabra = t.In(t.Alice, ZoneType.Hand, "Ravenous Chupacabra");
        var bear = t.In(t.Bob, ZoneType.Battlefield, "Phantasmal Bear");
        t.PreferTargets.Add(bear.InstanceId);
        var stacks = StacksAtPriority(t, bear);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(chupacabra)));

        t.Problems.Should().BeEmpty();
        stacks.Should().Contain(s => s.Stack.SequenceEqual(new[] { "Ravenous Chupacabra trigger", "Phantasmal Bear trigger" })
                && s.Zone == ZoneType.Battlefield,
            "CR 603.2e — Phantasmal Bear became the target of an ability, and its trigger went on before priority");
        stacks.Should().NotContain(s => s.Stack.SequenceEqual(new[] { "Ravenous Chupacabra trigger" }) && s.Zone == ZoneType.Battlefield,
            "CR 117.5 — nobody gets priority while the bear's trigger waits");
        stacks.Should().Contain(s => s.Stack.SequenceEqual(new[] { "Ravenous Chupacabra trigger" }) && s.Zone == ZoneType.Graveyard,
            "the bear's own trigger resolved first and sacrificed it, while the destroy still waited");
        bear.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task AValiantCreature_TargetedByItsControllersOwnTrigger_GetsItsCounter()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Spiteful Hexmage"], Battlefield: ["Heartfire Hero", "Swamp"]),
            new Seat());
        var hexmage = t.In(t.Alice, ZoneType.Hand, "Spiteful Hexmage");
        var hero = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Heartfire Hero");
        t.PreferTargets.Add(hero.InstanceId);
        var stacks = StacksAtPriority(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(hexmage)));

        t.Problems.Should().BeEmpty();
        stacks.Should().Contain(s => s.SequenceEqual(new[] { "Spiteful Hexmage trigger", "Heartfire Hero trigger" }),
            "valiant: the hero became the target of an ability its controller controls");
        hero.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "valiant put its counter on it");
    }

    [Fact]
    public async Task ATriggersStateBasedActionThatTriggersAgain_IsAllOnTheStackBeforePriority()
    {
        // Fury's 4 damage kills Protective Parents (CR 704.5g); its dies
        // trigger targets Phantasmal Bear, whose own trigger triggers on that
        // (CR 603.2e). Both are on the stack before anyone has priority.
        var t = LiveTable.Create(
            new Seat(Hand: ["Fury"], Battlefield: Lands("Mountain", 5)),
            new Seat(Battlefield: ["Protective Parents", "Phantasmal Bear"]));
        var fury = t.In(t.Alice, ZoneType.Hand, "Fury");
        var parents = t.In(t.Bob, ZoneType.Battlefield, "Protective Parents");
        var bear = t.In(t.Bob, ZoneType.Battlefield, "Phantasmal Bear");
        t.PreferTargets.Add(parents.InstanceId);
        t.PreferTargets.Add(bear.InstanceId);
        var stacks = StacksAtPriority(t, bear);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(fury)));

        t.Problems.Should().BeEmpty();
        parents.Zone.Should().Be(ZoneType.Graveyard);
        stacks.Should().Contain(s => s.Stack.SequenceEqual(new[] { "Protective Parents trigger", "Phantasmal Bear trigger" })
                && s.Zone == ZoneType.Battlefield,
            "CR 603.3b, 117.5 — the dies trigger, then the trigger its target made, before priority");
        stacks.Should().NotContain(s => s.Stack.SequenceEqual(new[] { "Protective Parents trigger" }) && s.Zone == ZoneType.Battlefield,
            "nobody gets priority while Phantasmal Bear's trigger waits");
        bear.Zone.Should().Be(ZoneType.Graveyard, "sacrificed by its own trigger");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name.Contains("Role"),
            "the dies trigger lost its only target, so it did not resolve (CR 608.2b)");
    }

    [Fact]
    public async Task AtThreeSeats_WardOfTheThirdSeat_CountersTheTriggerTargetingIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ravenous Chupacabra"], Battlefield: Lands("Swamp", 4)),
            new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Battlefield: ["Tolarian Terror"]));
        var chupacabra = t.In(t.Alice, ZoneType.Hand, "Ravenous Chupacabra");
        var terror = t.In(t.Carol, ZoneType.Battlefield, "Tolarian Terror");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(terror.InstanceId);
        var stacks = StacksAtPriority(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(chupacabra)));

        t.Problems.Should().BeEmpty();
        t.Facade.Seats.Should().HaveCount(3);
        stacks.Should().Contain(s => s.SequenceEqual(new[] { "Ravenous Chupacabra trigger", "Tolarian Terror trigger" }),
            "Carol is an opponent of Alice's (CR 702.21a), so her Tolarian Terror's ward triggered");
        stacks.Should().NotContain(s => s.SequenceEqual(new[] { "Ravenous Chupacabra trigger" }));
        terror.Zone.Should().Be(ZoneType.Battlefield, "ward countered the trigger");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }
}
