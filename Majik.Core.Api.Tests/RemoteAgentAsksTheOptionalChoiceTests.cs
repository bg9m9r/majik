using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4134 — a person's seat (<see cref="RemoteAgent"/>) is asked every optional
/// choice, whichever agent method the engine uses: the "you may" method
/// (<see cref="IPlayerAgent.ChooseOptionalAsync"/>), the intent-only yes/no
/// (a bot's answer, whose interface default would decide for the person) and
/// <see cref="IPlayerAgent.ChooseAndOrderFromHandAsync"/> (whose default
/// passes no game context). Each waits for the person's answer and returns it.
/// </summary>
public class RemoteAgentAsksTheOptionalChoiceTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChooseOptional_PromptsWithTheQuestionAndTheSourceCard_AndReturnsTheAnswer(bool answer)
    {
        IPlayerAgent agent = new RemoteAgent(_alice);
        var task = agent.ChooseOptionalAsync("Sacrifice Sanctum of Ugin?", BotIntent.Tutor, "Sanctum of Ugin");

        var remote = (RemoteAgent)agent;
        remote.HasPending.Should().BeTrue("the person is asked; the intent does not answer for them");
        remote.PendingPayload!.YesNoView!.Question.Should().Be("Sacrifice Sanctum of Ugin?");
        remote.PendingPayload.YesNoView.SourceCardName.Should().Be("Sanctum of Ugin");
        task.IsCompleted.Should().BeFalse();

        remote.Submit(new ChooseYesNoCommand(answer) { PlayerId = _alice.Id });
        (await task).Should().Be(answer);
    }

    [Theory]
    [InlineData(BotIntent.Tutor)]
    [InlineData(BotIntent.OpeningHandLeyline)]
    [InlineData(BotIntent.LoseLife | BotIntent.CostToDecline)]
    public async Task TheIntentOnlyYesNo_IsAskedOfThePerson_NotAnsweredByTheHeuristic(BotIntent intent)
    {
        IPlayerAgent agent = new RemoteAgent(_alice);
        var task = agent.ChooseYesNoAsync("Begin with it on the battlefield?", intent);

        var remote = (RemoteAgent)agent;
        remote.HasPending.Should().BeTrue();
        remote.PendingPayload!.YesNoView!.Question.Should().Be("Begin with it on the battlefield?");
        task.IsCompleted.Should().BeFalse("the heuristic would have answered at once");

        remote.Submit(new ChooseYesNoCommand(false) { PlayerId = _alice.Id });
        (await task).Should().BeFalse("the person declined");
    }

    [Fact]
    public async Task ChooseAndOrderFromHand_PromptsThePerson_AndReturnsTheirOrder()
    {
        var a = new Creature("A", "{1}", 1, 1) { Owner = _alice };
        var b = new Creature("B", "{1}", 1, 1) { Owner = _alice };
        var c = new Creature("C", "{1}", 1, 1) { Owner = _alice };
        IPlayerAgent agent = new RemoteAgent(_alice);
        var task = agent.ChooseAndOrderFromHandAsync(_alice, new ICard[] { a, b, c }, 2, BotIntent.LibraryReorder);

        var remote = (RemoteAgent)agent;
        remote.HasPending.Should().BeTrue("the person chooses which cards go back and in what order");
        task.IsCompleted.Should().BeFalse();

        remote.Submit(new ChoiceCommand("OrderedPickN", new[] { c.InstanceId, a.InstanceId }) { PlayerId = _alice.Id });
        (await task).Should().Equal(c, a);
    }
}
