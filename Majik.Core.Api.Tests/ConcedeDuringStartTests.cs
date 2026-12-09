using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Events;
using Majik.Core.Random;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// A concession a prompt observer makes inside <see cref="GameFacade.StartFullGameAsync"/>
/// (before the start call has returned) is taken up by the run, not on the caller's flow
/// while the engine is mid-run on it (#5271; CR 104.3a, 800.4).
/// </summary>
[Collection(FuzzCollection.Name)]
public sealed class ConcedeDuringStartTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task FullGame_AConcessionMadeFromTheFirstPromptsObserverInsideStart_IsHonouredOnce(int seats)
    {
        var facade = GameFacade.Create(FacadeSeats.Table(seats));
        var events = new List<EventDto>();
        facade.Subscribe(e => { lock (events) events.Add(e); });
        var conceder = facade.Seats[1];
        Task? conceded = null;
        bool? doneInsideTheObserver = null;
        var submits = new List<Task>();

        using var sub = facade.SubscribePrompts(p =>
        {
            if (conceded is null)
            {
                conceded = facade.ConcedeAsync(conceder.Id);
                doneInsideTheObserver = conceded.IsCompleted;
            }
            if (facade.RemoteAgentOf(p.PlayerId).IsClosed) return;
            GameCommand answer = p.ExpectedKinds.Contains(nameof(MulliganCommand)) ? new MulliganCommand(Keep: true)
                : CleanupDiscardAnswer.For(p) is { } discard ? discard
                : new PassPriorityCommand();
            lock (submits) submits.Add(facade.SubmitAsync(answer with { PlayerId = p.PlayerId }));
        });

        await facade.StartFullGameAsync(maxTurns: 2 * seats, rng: new GameRandom(11)).WaitAsync(HangGuard.Bound);

        var result = await facade.FullGameTask!.WaitAsync(HangGuard.Bound);
        await conceded!.WaitAsync(HangGuard.Bound);
        Task[] all; lock (submits) all = submits.ToArray();
        await Task.WhenAll(all).WaitAsync(HangGuard.Bound);

        doneInsideTheObserver.Should().BeFalse(
            "the engine is mid-run on this flow: the concession waits for the run instead of settling on the caller's flow");
        conceder.HasLost.Should().BeTrue("CR 104.3a");
        if (seats == 2)
        {
            result.Winner.Should().BeSameAs(facade.Seats[0], "CR 104.2a");
        }
        else
        {
            result.Winner.Should().BeNull("CR 800.4: the others played on to the turn limit");
        }
        List<EventDto> lost; lock (events) lost = events.Where(e => e.Type == nameof(PlayerLostEvent)).ToList();
        lost.Should().ContainSingle();
    }
}
