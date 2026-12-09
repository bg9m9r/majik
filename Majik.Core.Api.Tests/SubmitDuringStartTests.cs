using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Random;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// A submit a prompt observer makes inside <see cref="GameFacade.StartAsync"/> or
/// <see cref="GameFacade.StartFullGameAsync"/> (before the start call has returned) must
/// return when the run ends, not wait for a next prompt that never comes (#5266).
/// </summary>
[Collection(FuzzCollection.Name)]
public sealed class SubmitDuringStartTests
{
    private static GameFacade NewFacade()
    {
        var deck = Enumerable.Range(0, 20).Select(_ => (ICard)new Land("Forest")).ToList();
        return GameFacade.Create("Alice", "Bob", deck, deck.ToList());
    }

    private static IDisposable AnswerEveryPrompt(GameFacade facade, List<Task> submits) =>
        facade.SubscribePrompts(p =>
        {
            GameCommand? answer = null;
            if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
                answer = new PassPriorityCommand { PlayerId = p.PlayerId };
            else if (p.ExpectedKinds.Contains(nameof(MulliganCommand)))
                answer = new MulliganCommand(Keep: true) { PlayerId = p.PlayerId };
            if (answer == null) return;
            lock (submits) submits.Add(facade.SubmitAsync(answer));
        });

    [Fact]
    public async Task SingleRound_ASubmitMadeFromAnObserverInsideStart_ReturnsWhenTheRoundEnds()
    {
        var facade = NewFacade();
        var submits = new List<Task>();
        using var sub = AnswerEveryPrompt(facade, submits);

        await facade.StartAsync().WaitAsync(HangGuard.Bound);

        await facade.RoundTask!.WaitAsync(HangGuard.Bound);
        Task[] all; lock (submits) all = submits.ToArray();
        all.Should().NotBeEmpty();
        await Task.WhenAll(all).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task FullGame_ASubmitMadeFromAnObserverInsideStart_ReturnsWhenTheGameEnds()
    {
        var facade = NewFacade();
        var submits = new List<Task>();
        using var sub = AnswerEveryPrompt(facade, submits);

        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1))
            .WaitAsync(HangGuard.Bound);

        await facade.FullGameTask!.WaitAsync(HangGuard.Bound);
        Task[] all; lock (submits) all = submits.ToArray();
        all.Should().NotBeEmpty();
        await Task.WhenAll(all).WaitAsync(HangGuard.Bound);
    }
}
