using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3667: target legality in a real game through <see cref="GameFacade"/>
/// with two remote seats. A spell or ability on the stack is offered as a
/// target only when its request names that kind (CR 115.1, 113.3). An ability
/// is offered and announced like any other target. In the gate game the bot
/// aimed Counterspell at a triggered ability; here the remote seat is not even
/// offered one.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    public async Task Counterspell_WithAProwessTriggerAboveTheSpell_IsOfferedOnlyTheSpell_AndCountersIt()
    {
        var alice = new Seat { Hand = ["Counterspell"], Lands = Lands(CardSubtype.Island, 2) };
        var bob = new Seat { Hand = ["Lightning Bolt"], Battlefield = ["Monastery Swiftspear"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, bob);
        var bolt = t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand)!;
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                lock (offered) offered.AddRange(p.StackCandidates?.Select(c => $"{c.Kind}:{c.CardName}") ?? []);
        };

        await Play(t, alice, bob, 1, 1,
            new Step(false, "Lightning Bolt", () => true) { Targets = ["Alice"] },
            new Step(true, "Counterspell", () => bolt.Zone == ZoneType.Stack) { Targets = ["Lightning Bolt"] });

        offered.Should().Equal(new[] { "Spell:Lightning Bolt" },
            "the prowess trigger above Bolt is an ability, not a legal target for 'target spell'");
        t.Alice.LifeTotal.Should().Be(20, "the countered Bolt does not resolve");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public Task ConsignToMemory_IsOfferedATriggeredAbility_AndCountersIt() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Consign to Memory", ConsignToMemory_IsOfferedATriggeredAbility_AndCountersIt_WhenCast);

    private async Task ConsignToMemory_IsOfferedATriggeredAbility_AndCountersIt_WhenCast()
    {
        var alice = new Seat { Hand = ["Consign to Memory"], Lands = [CardSubtype.Island] };
        var bob = new Seat { Hand = ["Wall of Omens"], Lands = Lands(CardSubtype.Plains, 2) };
        var t = Build(alice, bob);
        var wall = t.Find(t.Bob, "Wall of Omens", ZoneType.Hand)!;
        var drawsAfterWall = 0;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardDrawnEvent>(e =>
        {
            if (ReferenceEquals(e.Player, t.Bob) && wall.Zone == ZoneType.Battlefield) Interlocked.Increment(ref drawsAfterWall);
        });
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                lock (offered) offered.AddRange(p.StackCandidates?.Select(c => $"{c.Kind}:{c.CardName}") ?? []);
        };
        var abilityTargets = 0;
        t.Facade.EventBus.Subscribe<TargetsChosenEvent>(e =>
        {
            if (e.Targets.OfType<Majik.Core.Targeting.Target>().Any(tg => tg.TargetType == Majik.Core.Targeting.TargetType.Ability))
                Interlocked.Increment(ref abilityTargets);
        });

        await Play(t, alice, bob, 1, 1,
            new Step(false, "Wall of Omens", () => true),
            new Step(true, "Consign to Memory", () => wall.Zone == ZoneType.Battlefield) { Targets = ["Wall of Omens trigger"] });

        offered.Should().Contain("TriggeredAbility:Wall of Omens trigger");
        abilityTargets.Should().Be(1, "CR 115.1 — the ability chosen as a target is announced");
        drawsAfterWall.Should().Be(0, "the countered enter trigger draws nothing (one turn: Bob, on the play, has no draw step)");
    }
}
