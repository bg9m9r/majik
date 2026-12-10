using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

public sealed class LiveTableRefusalTests
{
    [Fact]
    public async Task RejectedPriorityAction_PassesOnTheSamePrompt()
    {
        var t = LiveTable.Create(new Seat(), new Seat());

        await t.RunAsync(t.InMain(() => new PlayLandCommand(Guid.Empty)));

        AssertRecovered(t, "PlayLandCommand rejected");
    }

    [Fact]
    public async Task RejectedAttack_ContinuesCombatWithNoAttackers()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Forest"]), new Seat());
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Forest").InstanceId);

        await t.RunAsync(_ => null);

        AssertRecovered(t, "DeclareAttackersCommand rejected");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task RejectedBlock_ContinuesCombatWithNoBlockers()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Serra Angel"]), new Seat(Battlefield: ["Grizzly Bears"]));
        var angel = t.In(t.Alice, ZoneType.Battlefield, "Serra Angel");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.Attack.Add(angel.InstanceId);
        t.Blocks.Add((bears.InstanceId, angel.InstanceId));

        await t.RunAsync(_ => null);

        AssertRecovered(t, "DeclareBlockersCommand rejected: Illegal block");
        t.Problems[0].Should().Contain("lacks flying or reach");
        t.Bob.LifeTotal.Should().Be(16);
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task RejectedTarget_UsesTheDefaultTarget()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.TargetAnswer = _ => new ChooseTargetsCommand([Guid.Empty]);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        AssertRecovered(t, "ChooseTargetsCommand rejected");
        t.Bob.LifeTotal.Should().Be(17);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedManaSource_UsesAutoPay(bool retryIsAlsoRejected)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.ManaAnswer = _ => new ChooseManaCommand([Guid.Empty]);
        if (retryIsAlsoRejected) t.ManaAnswerAfterRefusal = _ => new ChooseManaCommand([Guid.Empty]);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        AssertRecovered(t, "ChooseManaCommand rejected", rejections: retryIsAlsoRejected ? 2 : 1);
        t.Bob.LifeTotal.Should().Be(17);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusedAutoPay_BacksOutOfTheCast(bool tryInvalidSourceFirst)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Forest", "Goldhound"]), new Seat());
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        if (tryInvalidSourceFirst) t.ManaAnswer = _ => new ChooseManaCommand([Guid.Empty]);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)));

        AssertRecovered(t, "ChooseManaCommand rejected", rejections: tryInvalidSourceFirst ? 2 : 1);
        bears.Zone.Should().Be(ZoneType.Hand, "auto-pay cannot choose to sacrifice Goldhound");
    }

    [Fact]
    public async Task WhenTheDefaultWouldAlsoBeIllegal_TheTableStopsAtTheRefusal()
    {
        // Legion Warboss creates a Goblin that must attack this combat (CR 508.1d).
        var t = LiveTable.Create(new Seat(Battlefield: ["Legion Warboss", "Mountain"]), new Seat());
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Mountain").InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().HaveCount(2).And.OnlyContain(p => p.StartsWith("DeclareAttackersCommand rejected"));
        t.Facade.FullGameTask!.IsCompletedSuccessfully.Should().BeFalse();
        t.StepsSeen.Should().NotContain(StepStateType.PostCombatMain);
    }

    [Fact]
    public async Task UnansweredOpeningHandPrompt_IsReleasedWhenTheTableStops()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Leyline of the Void"]), new Seat());
        t.Observe = p =>
        {
            if (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)))
                throw new InvalidOperationException("opening-hand script failed");
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().ContainSingle().Which.Should().Be("script threw: opening-hand script failed");
        t.Facade.FullGameTask!.IsCompleted.Should().BeTrue();
        t.Prompts.Should().NotContain(p => p.ExpectedKinds.Contains(nameof(PassPriorityCommand)));
    }

    private static void AssertRecovered(LiveTable t, string rejection, int rejections = 1)
    {
        t.Problems.Should().HaveCount(rejections).And.OnlyContain(p => p.StartsWith(rejection));
        t.Facade.FullGameTask!.IsCompletedSuccessfully.Should().BeTrue();
        t.StepsSeen.Should().Contain(StepStateType.PostCombatMain);
    }
}
