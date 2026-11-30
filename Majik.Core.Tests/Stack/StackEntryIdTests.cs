using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Stack;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Stack;

/// <summary>
/// CR 603.3 — each firing of a triggered ability is its own stack object. The
/// engine pushes the registered ability object once per firing; the stack gives
/// each copy its own entry id (StackEntryIds.Repeat for repeats) and the add /
/// resolve events carry it. Resolution behaviour is unchanged.
/// </summary>
public class StackEntryIdTests
{
    [Fact]
    public void ARepeatPushOfOneTrigger_GetsItsOwnEntryId_AndTheEventsCarryIt()
    {
        var bus = new EventBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var alice = new Player("Alice", 20);
        var source = new Creature("Writhing Chrysalis", "{2}{B}{G}", 2, 3);
        source.SetOwner(alice); source.SetController(alice);
        alice.Zones.Battlefield.AddCard(source); source.SetZone(ZoneType.Battlefield);
        var resolved = 0;
        var trigger = new TriggeredAbility(source, alice, Triggers.OnEnterBattlefieldSelf(source),
            effects: new IEffect[] { new Effect("Create a 0/1 Eldrazi Spawn.", () => resolved++) });
        var added = new List<Guid?>();
        var resolvedIds = new List<Guid?>();
        bus.Subscribe<StackObjectAddedEvent>(e => added.Add(e.EntryId));
        bus.Subscribe<StackObjectResolvedEvent>(e => resolvedIds.Add(e.EntryId));

        stack.Push(trigger);
        stack.Push(trigger);

        var ids = stack.GetEntryIds();
        ids.Should().Equal(trigger.Id, StackEntryIds.Repeat(trigger.Id, 1));
        added.Should().Equal(ids.Cast<Guid?>());
        stack.TopEntryId.Should().Be(ids[1]);

        var resolver = new Majik.Core.Services.StackResolver(bus);
        resolver.ResolveTop(stack);
        resolver.ResolveTop(stack);
        resolvedIds.Should().Equal(ids[1], ids[0]);
        resolved.Should().Be(2, "both firings still resolve the shared ability");
        stack.GetEntryIds().Should().BeEmpty();
    }

    private static (Majik.Core.Stack.Stack Stack, TriggeredAbility Trigger, Func<int> Resolved) TwoFirings()
    {
        var stack = new Majik.Core.Stack.Stack(new EventBus());
        var alice = new Player("Alice", 20);
        var source = new Creature("Writhing Chrysalis", "{2}{B}{G}", 2, 3);
        source.SetOwner(alice); source.SetController(alice);
        alice.Zones.Battlefield.AddCard(source); source.SetZone(ZoneType.Battlefield);
        var resolved = 0;
        var trigger = new TriggeredAbility(source, alice, Triggers.OnEnterBattlefieldSelf(source),
            effects: new IEffect[] { new Effect("Create a 0/1 Eldrazi Spawn.", () => resolved++) });
        stack.Push(trigger);
        stack.Push(trigger);
        return (stack, trigger, () => resolved);
    }

    /// <summary>#4200 — CR 113.7 / 603.3: an ability on the stack is offered as
    /// a target once per entry, each naming its entry; removing one entry
    /// (CR 701.5a) leaves the other with its entry id, and it still resolves.</summary>
    [Fact]
    public void RemovingOneEntryOfAnAbility_LeavesItsOtherFiring()
    {
        var (stack, trigger, resolved) = TwoFirings();
        var ids = stack.GetEntryIds();
        var entries = stack.TargetableEntries();
        entries.Should().Equal(new StackEntry(trigger, ids[0]), new StackEntry(trigger, ids[1]));
        entries.Select(e => e.Id).Should().Equal(ids, "an entry is identified by its entry id");

        stack.Remove(entries[1]).Should().BeTrue();

        stack.GetEntryIds().Should().Equal(ids[0]);
        stack.Contains(entries[1]).Should().BeFalse();
        stack.Contains(entries[0]).Should().BeTrue();
        stack.Remove(entries[1]).Should().BeFalse("that entry is gone");
        new Majik.Core.Services.StackResolver(new EventBus()).ResolveTop(stack);
        resolved().Should().Be(1, "the other firing still resolves");
    }

    /// <summary>#4200 — removing a bare ability object takes its topmost entry
    /// only; a spell is offered as itself.</summary>
    [Fact]
    public void RemovingABareAbility_TakesItsTopmostEntryOnly()
    {
        var (stack, trigger, _) = TwoFirings();
        var ids = stack.GetEntryIds();

        stack.Remove(trigger).Should().BeTrue();

        stack.GetEntryIds().Should().Equal(ids[0]);
        stack.Contains(trigger).Should().BeTrue();
    }

    [Fact]
    public void AStackEntry_IsNeverPushed()
    {
        var (stack, trigger, _) = TwoFirings();
        var push = () => stack.Push(new StackEntry(trigger, Guid.NewGuid()));
        push.Should().Throw<ArgumentException>();
    }
}
