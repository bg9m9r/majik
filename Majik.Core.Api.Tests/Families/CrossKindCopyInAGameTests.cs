using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

public sealed class CrossKindCopyInAGameTests
{
    [Fact]
    public async Task ARegisteredReplacementAppliesToTheCopiersController()
    {
        using var game = new TestGame();
        var donor = game.Place(game.Bob, "Winding Constrictor");
        game.Script(game.Alice).QueueFromPile(donor);
        var copy = (Permanent)await game.EnterAsync(game.Alice, "Imposter Mech");
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");

        CountersService.Add(bears, CounterType.PlusOnePlusOne, 1, game.Services.Replacements, game.Services.EventBus);

        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }

    [Fact]
    public async Task CopiedTargetRequestLetsTheCopiersControllerChooseAndConnive()
    {
        using var game = new TestGame(new TestSeat(Deck: ["Lightning Bolt"]), new TestSeat());
        var donor = game.Place(game.Bob, "Mob Lookout");
        var target = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueFromPile(donor);
        game.Script(game.Alice).QueueTargets([target]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());

        await game.EnterAsync(game.Alice, "Imposter Mech");
        await game.ResolveAsync();

        target.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        game.Alice.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Name.Should().Be("Lightning Bolt");
        game.Bob.Zones.Graveyard.GetCards().Should().BeEmpty();
    }

    // Rule 707.2, 707.5 — even when the copier is a noncreature artifact, the
    // entering object's own trigger explores with its controller's library.
    [Theory]
    [InlineData("Imposter Mech", "Merfolk Branchwalker", 1)]
    [InlineData("Machine God's Effigy", "Merfolk Branchwalker", 1)]
    [InlineData("Imposter Mech", "Jadelight Ranger", 2)]
    [InlineData("Machine God's Effigy", "Seekers' Squire", 1)]
    [InlineData("Clone", "Merfolk Branchwalker", 1)]
    public async Task CopiedExploreUsesTheEnteringPermanentAndItsController(string copier, string donor, int count)
    {
        using var game = new TestGame(new TestSeat(Deck: ["Lightning Bolt", "Shock"]), new TestSeat());
        var original = (Permanent)game.Place(game.Bob, donor);
        game.Script(game.Alice).QueueFromPile(original);
        var events = game.Record<KeywordActionEvent>();

        var copy = (Permanent)await game.EnterAsync(game.Alice, copier);
        await game.ResolveAsync();

        copy.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.Compute(copy).Name.Should().Be(original.Name);
        events.Should().HaveCount(count).And.OnlyContain(e => e.Action == KeywordActionFamilies.Explore
            && e.Player == game.Alice && e.Objects.Single() == copy);
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(count);
        original.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }
}
