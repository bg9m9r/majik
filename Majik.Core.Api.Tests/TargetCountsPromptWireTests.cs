using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4349 — a targets prompt says how many targets its requirement takes
/// (<see cref="Dtos.PromptDto.TargetsView"/>): the fewest and the most, and
/// which of the spell's or ability's requirements it is. "Up to one target"
/// (CR 115.1b, 601.2c, 602.2b) has a minimum of 0, so a client can offer "no
/// target"; before this field the client could only guess and required one.
/// </summary>
public sealed class TargetCountsPromptWireTests
{
    private static (RemoteAgent Agent, Player Alice, Player Bob, Creature Bear, Majik.Core.Game.GameContext Ctx) Table()
    {
        var alice = new Player("Alice", 20);
        var bob = new Player("Bob", 20);
        var bear = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = bob, Controller = bob, Zone = ZoneType.Battlefield };
        bob.Zones.Battlefield.AddCard(bear);
        var cards = new Dictionary<Guid, ICard> { [bear.InstanceId] = bear };
        var players = new Dictionary<Guid, Player> { [alice.Id] = alice, [bob.Id] = bob };
        var agent = new RemoteAgent(alice, id => cards.GetValueOrDefault(id), id => players.GetValueOrDefault(id));
        var ctx = new Majik.Core.Game.GameContext(
            alice, new[] { alice, bob }, alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain,
            new Majik.Core.Stack.Stack(new Majik.Core.Events.EventBus()));
        return (agent, alice, bob, bear, ctx);
    }

    [Fact]
    public void AnUpToOneTargetPrompt_SaysItsMinimumIsZeroAndItsMaximumOne()
    {
        var (agent, alice, _, bear, ctx) = Table();
        var req = new TargetRequest("up to one target creature", 0, 1, new object[] { bear });

        _ = agent.ChooseTargetsAsync(ctx, req);

        var view = agent.PendingPayload!.TargetsView;
        view.Should().NotBeNull("a targets prompt says how many targets it takes");
        view!.MinTargets.Should().Be(0, "CR 115.1b — \"up to one\" allows zero targets");
        view.MaxTargets.Should().Be(1);
        view.RequirementIndex.Should().Be(0);
        view.RequirementCount.Should().Be(1);
        agent.PendingPayload.Label.Should().Be("up to one target creature");
        agent.Submit(new ChooseTargetsCommand(Array.Empty<Guid>()) { PlayerId = alice.Id });
    }

    [Fact]
    public void ARequiredTargetPrompt_SaysItsMinimumIsOne()
    {
        var (agent, alice, _, bear, ctx) = Table();
        var req = new TargetRequest("target creature", 1, 1, new object[] { bear });

        _ = agent.ChooseTargetsAsync(ctx, req);

        var view = agent.PendingPayload!.TargetsView!;
        (view.MinTargets, view.MaxTargets).Should().Be((1, 1));
        agent.Submit(new ChooseTargetsCommand(new[] { bear.InstanceId }) { PlayerId = alice.Id });
    }

    [Fact]
    public async Task ZeroTargets_ForAnUpToRequirement_IsAccepted()
    {
        var (agent, alice, _, bear, ctx) = Table();
        var req = new TargetRequest("up to one target creature", 0, 1, new object[] { bear });

        var task = agent.ChooseTargetsAsync(ctx, req);
        agent.Submit(new ChooseTargetsCommand(Array.Empty<Guid>()) { PlayerId = alice.Id });

        (await task).Should().BeEmpty("CR 601.2c — zero targets is a legal choice for \"up to one\"");
    }

    [Fact]
    public async Task MoreTargetsThanTheMaximum_IsRefused_AndThePromptStaysOpen()
    {
        var (agent, alice, bob, bear, ctx) = Table();
        var req = new TargetRequest("up to one target creature or player", 0, 1, new object[] { bear, bob });

        var task = agent.ChooseTargetsAsync(ctx, req);
        var tooMany = () => agent.Submit(new ChooseTargetsCommand(new[] { bear.InstanceId, bob.Id }) { PlayerId = alice.Id });

        tooMany.Should().Throw<InvalidOperationException>().WithMessage("*at most 1*");
        agent.PendingPayload!.TargetsView.Should().NotBeNull("the prompt is still open for a corrected answer");
        agent.Submit(new ChooseTargetsCommand(new[] { bear.InstanceId }) { PlayerId = alice.Id });
        (await task).Should().ContainSingle().Which.Should().BeSameAs(bear);
    }

    [Fact]
    public void TheSecondOfTwoRequirements_SaysSo()
    {
        var (agent, alice, _, bear, ctx) = Table();
        var req = new TargetRequest("any other target", 1, 1, new object[] { bear }) { RequirementIndex = 1, RequirementCount = 2 };

        _ = agent.ChooseTargetsAsync(ctx, req);

        var view = agent.PendingPayload!.TargetsView!;
        (view.RequirementIndex, view.RequirementCount).Should().Be((1, 2));
        agent.Submit(new ChooseTargetsCommand(new[] { bear.InstanceId }) { PlayerId = alice.Id });
    }

    [Fact]
    public void APromptWithNoCandidatePool_StillSaysItsCounts()
    {
        var (agent, alice, _, _, ctx) = Table();
        var req = new TargetRequest("up to two target creatures", 0, 2, Array.Empty<object>());

        _ = agent.ChooseTargetsAsync(ctx, req);

        var view = agent.PendingPayload!.TargetsView!;
        (view.MinTargets, view.MaxTargets).Should().Be((0, 2));
        agent.Submit(new ChooseTargetsCommand(Array.Empty<Guid>()) { PlayerId = alice.Id });
    }
}
