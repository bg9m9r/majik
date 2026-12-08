using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4617 review: combat damage is dealt at once (CR 510.2). The life a
/// lifelink source's damage gives is one life-gaining event for that source,
/// however many objects and players it damaged; two lifelink sources are two
/// events (CR 119.9, 702.15b; Ajani's Pridemate rulings).
/// </summary>
public sealed class LifelinkSimultaneousDamageInAGameTests
{
    private static int PlusOneCounters(Card card) => ((Permanent)card).Counters.Count(CounterType.PlusOnePlusOne);

    [Fact]
    public async Task OneLifelinkSource_DamagingTwoBlockers_IsOneGain()
    {
        var game = new TestGame(alice: new(Deck: ["Swamp"]));
        var alice = game.Alice;
        var child = (Creature)game.Place(alice, "Child of Night");
        var pridemate = game.Place(alice, "Ajani's Pridemate");
        var first = (Creature)game.Place(game.Bob, "Llanowar Elves");
        var second = (Creature)game.Place(game.Bob, "Llanowar Elves");
        var gains = new List<LifeChangedEvent>();
        game.Services.EventBus.Subscribe<LifeChangedEvent>(e => { if (ReferenceEquals(e.Player, alice)) gains.Add(e); });
        game.Script(alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(child, game.Bob)]));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([
            new BlockerDeclaration(first, child),
            new BlockerDeclaration(second, child),
        ]));

        await game.RunTurnAsync(alice);

        first.Zone.Should().Be(Zones.ZoneType.Graveyard, "Child of Night assigned 1 damage to each blocker");
        second.Zone.Should().Be(Zones.ZoneType.Graveyard);
        alice.LifeTotal.Should().Be(22);
        gains.Should().ContainSingle("one source dealing damage at once is one life-gaining event (CR 119.9)");
        PlusOneCounters(pridemate).Should().Be(1);
    }

    [Fact]
    public async Task TwoLifelinkSources_AreTwoGains()
    {
        var game = new TestGame(alice: new(Deck: ["Swamp"]));
        var alice = game.Alice;
        var one = (Creature)game.Place(alice, "Child of Night");
        var two = (Creature)game.Place(alice, "Child of Night");
        var pridemate = game.Place(alice, "Ajani's Pridemate");
        game.Script(alice).QueueAttackers(new CombatPlan([
            new AttackerDeclaration(one, game.Bob),
            new AttackerDeclaration(two, game.Bob),
        ]));

        await game.RunTurnAsync(alice);

        alice.LifeTotal.Should().Be(24);
        game.Bob.LifeTotal.Should().Be(16);
        PlusOneCounters(pridemate).Should().Be(2, "each lifelink source is its own life-gaining event");
    }
}
