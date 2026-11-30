using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4187 — "you may" triggers whose effects live outside CardData must work in
/// a real game (deck-built cards, GameFacade):
/// <list type="bullet">
/// <item>Basking Broodscale: "Whenever one or more +1/+1 counters are put on
/// this creature, you may create a 0/1 colorless Eldrazi Spawn". Adapt puts
/// the counter through the resolving game's services, so the trigger sees
/// it.</item>
/// <item>Arcbound Worker's modular (CR 702.43a): "When this creature dies, you
/// may put a +1/+1 counter on target artifact creature for each +1/+1 counter
/// on this creature". The target is chosen (any artifact creature, not the
/// first one found) and its controller may decline.</item>
/// </list>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BuildTimeTriggersInAGameTests
{
    private static readonly string[] Lands = ["Forest", "Forest", "Forest", "Mountain", "Mountain", "Mountain"];

    private static ActivateAbilityCommand Activate(ICard card) =>
        new(card.InstanceId, ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility).Id);

    [Theory]
    [InlineData(true)]
    [InlineData(false, Skip = "A seat's own \"you may\" reaches that seat with #4134 (PR #4190); until then the bot answers it")]
    public async Task BaskingBroodscale_Adapts_YesCreatesOneSpawn_NoCreatesNone(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Basking Broodscale"], Battlefield: Lands), new Seat());
        var broodscale = t.In(t.Alice, ZoneType.Hand, "Basking Broodscale");
        t.YesNoAnswer = yes;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(broodscale), () => Activate(broodscale)));

        t.Problems.Should().BeEmpty();
        ((Permanent)broodscale).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "Adapt 1");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Eldrazi Spawn").Should().Be(yes ? 1 : 0,
            "the counter Adapt puts on it triggers \"you may create\" (CR 603.5)");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false, Skip = "A seat's own \"you may\" reaches that seat with #4134 (PR #4190); until then the bot answers it")]
    public async Task ArcboundWorker_Dies_YesMovesTheCounter_NoDoesNot(bool yes)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Arcbound Worker", "Lightning Bolt"], Battlefield: [.. Lands, "Ornithopter"]),
            new Seat());
        var worker = t.In(t.Alice, ZoneType.Hand, "Arcbound Worker");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var countersAsItEntered = -1;
        t.YesNoAnswer = yes;
        t.PreferTargets.Add(worker.InstanceId);
        t.PreferTargets.Add(thopter.InstanceId);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(worker),
            () =>
            {
                countersAsItEntered = ((Permanent)worker).Counters.Count(CounterType.PlusOnePlusOne);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt"));
            }));

        t.Problems.Should().BeEmpty();
        countersAsItEntered.Should().Be(1, "modular 1: it enters with a counter");
        worker.Zone.Should().Be(ZoneType.Graveyard);
        ((Permanent)thopter).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(yes ? 1 : 0);
        ((Permanent)worker).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(yes ? 0 : 1,
            "declined, the counter stays recorded on the card");
    }

    /// <summary>CR 702.43a — "target artifact creature": the controller chooses,
    /// and it may be an opponent's. Modular used to take the first artifact
    /// creature of its controller's.</summary>
    [Fact]
    public async Task ArcboundWorker_Dies_TheCounterGoesOnTheChosenTarget_AnOpponentsArtifactCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Arcbound Worker", "Lightning Bolt"], Battlefield: [.. Lands, "Ornithopter"]),
            new Seat(Battlefield: ["Ornithopter"]));
        var worker = t.In(t.Alice, ZoneType.Hand, "Arcbound Worker");
        var mine = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var theirs = t.In(t.Bob, ZoneType.Battlefield, "Ornithopter");
        t.YesNoAnswer = true;
        t.PreferTargets.Add(worker.InstanceId);
        t.PreferTargets.Add(theirs.InstanceId);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(worker),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt"))));

        t.Problems.Should().BeEmpty();
        worker.Zone.Should().Be(ZoneType.Graveyard);
        ((Permanent)theirs).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "the chosen target gets the counter");
        ((Permanent)mine).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }
}
