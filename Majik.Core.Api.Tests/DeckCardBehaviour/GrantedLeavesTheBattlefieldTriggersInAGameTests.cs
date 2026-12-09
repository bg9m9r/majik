using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5237 — an ability a layer 6 effect gave a permanent that triggers when it
/// leaves the battlefield looks back in time (CR 603.10a, 603.6c): it is judged
/// by what the permanent had as it left, not by what its card has in its new zone
/// (CR 400.7). Before the fix the grant was taken off as the permanent left,
/// before anything looked at the move, so nothing triggered. The class is every
/// granted ability (<c>GrantedLeavesTheBattlefieldTriggerGuardTests</c>); these
/// are the cards of the pool that grant one, played through the facade.
/// </summary>
public sealed class GrantedLeavesTheBattlefieldTriggersInAGameTests
{
    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    /// <summary>Undying Malice: "Until end of turn, target creature gains 'When
    /// this creature dies, return it to the battlefield tapped under its owner's
    /// control with a +1/+1 counter on it.'" Bolted in the same turn, the Bears
    /// dies (CR 700.4), the granted ability looks back (CR 603.10a) and the card
    /// returns as a new object (CR 400.7) tapped, with its counter.</summary>
    [Fact]
    public async Task UndyingMalice_OnABoltedBears_ReturnsItTappedWithACounter()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Undying Malice", "Lightning Bolt"], Battlefield: ["Grizzly Bears", "Swamp", "Mountain"]),
            new Seat());
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var malice = t.In(t.Alice, ZoneType.Hand, "Undying Malice");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(bears.InstanceId);
        var died = false;
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e =>
            died |= ReferenceEquals(e.Card, bears) && e is { FromZone: ZoneType.Battlefield, ToZone: ZoneType.Graveyard });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(malice), () => LiveTable.Cast(bolt)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        died.Should().BeTrue("the Bolt killed the Bears (CR 120.4)");
        bears.Zone.Should().Be(ZoneType.Battlefield, "the granted dies ability returned it (CR 603.10a)");
        bears.IsTapped.Should().BeTrue("'tapped': the status it enters with (CR 110.5b)");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(bears);
    }

    /// <summary>Malakir Rebirth: "Choose target creature. You lose 2 life. Until
    /// end of turn, that creature gains 'When this creature dies, return it to the
    /// battlefield tapped under its owner's control.'"</summary>
    [Fact]
    public async Task MalakirRebirth_OnABoltedBears_ReturnsItTapped()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malakir Rebirth", "Lightning Bolt"], Battlefield: ["Grizzly Bears", "Swamp", "Mountain"]),
            new Seat());
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var rebirth = t.In(t.Alice, ZoneType.Hand, "Malakir Rebirth");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(rebirth), () => LiveTable.Cast(bolt)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(18, "Malakir Rebirth: you lose 2 life (CR 119.3)");
        bears.Zone.Should().Be(ZoneType.Battlefield, "the granted dies ability returned it (CR 603.10a)");
        bears.IsTapped.Should().BeTrue("'tapped': the status it enters with (CR 110.5b)");
    }

    /// <summary>Fake Your Own Death: "...gains 'When this creature dies, return it
    /// to the battlefield tapped under its owner's control and you create a
    /// Treasure token.'"</summary>
    [Fact]
    public async Task FakeYourOwnDeath_OnABoltedBears_ReturnsItTappedAndMakesATreasure()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Fake Your Own Death", "Lightning Bolt"], Battlefield: ["Grizzly Bears", "Swamp", "Swamp", "Mountain"]),
            new Seat());
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var fake = t.In(t.Alice, ZoneType.Hand, "Fake Your Own Death");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(fake), () => LiveTable.Cast(bolt)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Battlefield, "the granted dies ability returned it (CR 603.10a)");
        bears.IsTapped.Should().BeTrue();
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Treasure", "'you create a Treasure token' (CR 111.10)");
    }

    /// <summary>The bearer changes controller after it gets the ability: the
    /// ability is controlled by whoever controlled the bearer as it died (CR
    /// 603.3a, 603.10a), and its "you" is that player, not the caster and not the
    /// owner. Bob's Sower of Temptation takes Alice's Bears after Alice's Fake Your
    /// Own Death resolved (cast in response to Sower, so the grant came first).
    /// Bob Bolts it: Bob has the Treasure, and the Bears is back under Alice's
    /// control, as printed ("its owner's control").</summary>
    [Fact]
    public async Task FakeYourOwnDeath_OnABearsThatChangedController_IsTheControllersAsItDied()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Fake Your Own Death"], Battlefield: ["Grizzly Bears", "Swamp", "Swamp"]),
            new Seat(Hand: ["Sower of Temptation", "Lightning Bolt"], Battlefield: ["Island", "Island", "Island", "Island", "Mountain"]));
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var fake = t.In(t.Alice, ZoneType.Hand, "Fake Your Own Death");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(bears.InstanceId);
        var firings = new List<string>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, bears)) firings.Add(e.Ability.Controller.Name);
        });
        bool stolen = false, bolted = false, faked = false;
        GameCommand? Alice(PromptDto p)
        {
            if (faked || t.AliceTurn || !t.IsMain || t.StackCount != 1 || !HasPriority(p)) return null;
            faked = true;
            return LiveTable.Cast(fake);
        }
        GameCommand? Bob(PromptDto p)
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            if (!stolen)
            {
                stolen = true;
                return LiveTable.Cast(sower);
            }
            if (bolted || !faked || !ReferenceEquals(bears.Controller, t.Bob)) return null;
            bolted = true;
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        firings.Should().Equal("Bob");
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Treasure", "'you' is Bob, who controlled it as it died");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Treasure");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.Controller.Should().BeSameAs(t.Alice, "it returns under its owner's control");
        bears.IsTapped.Should().BeTrue();
    }

    /// <summary>An ability lost before the permanent left does not trigger:
    /// Undying Malice lasts until end of turn, and the Bears dies on Bob's turn.</summary>
    [Fact]
    public async Task UndyingMalice_AfterItsTurnEnded_DoesNotTrigger()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Undying Malice"], Battlefield: ["Grizzly Bears", "Swamp"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var malice = t.In(t.Alice, ZoneType.Hand, "Undying Malice");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(bears.InstanceId);
        var firings = 0;
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, bears)) firings++;
        });
        var bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (bolted || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            bolted = true;
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(t.InMain(() => LiveTable.Cast(malice)), Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        firings.Should().Be(0, "the grant ended with Alice's turn (CR 514.2)");
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }
}
