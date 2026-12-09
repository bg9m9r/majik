using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 104.3a — a conceding player leaves the game immediately. Once
/// <see cref="GameFacade.ConcedeAsync"/> is entered no command from either
/// seat is accepted and the engine never acts for the conceder; CR 104.4a —
/// if every player has lost, the game is a draw; a concession that arrives
/// after the game result exists is a no-op.
/// </summary>
[Trait("NotAGuard", "reflects only to arrange a race")]
public class ConcedeRaceTests
{
    // Only a hang reaches this: no assertion here is about how long it takes.
    private static readonly TimeSpan Hang = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task SubmitRacingConcede_RejectedSubmitsNeverApply_NoFault()
    {
        int appliedWithoutAcceptance = 0, accepted = 0, rejectedAsOver = 0;
        for (var i = 0; i < 200; i++)
        {
            var deck = Enumerable.Range(0, 10).Select(_ => (ICard)new Land("Forest")).ToList();
            var facade = GameFacade.Create("Alice", "Bob", deck, deck.ToList());
            var land = new Land("Forest");
            land.SetOwner(facade.Alice); land.SetController(facade.Alice);
            facade.Place(facade.Alice, land, ZoneType.Hand);
            var landEntered = false;
            facade.EventBus.Subscribe<CardMovedEvent>(e =>
            {
                if (ReferenceEquals(e.Card, land) && e.ToZone == Majik.Core.Zones.ZoneType.Battlefield) landEntered = true;
            });
            await facade.StartAsync();

            using var go = new ManualResetEventSlim();
            var submitAccepted = false;
            var submit = Task.Run(() =>
            {
                go.Wait();
                try
                {
                    facade.AliceAgent().Submit(new PlayLandCommand(land.InstanceId) { PlayerId = facade.Alice.Id });
                    submitAccepted = true;
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("game is over"))
                {
                    Interlocked.Increment(ref rejectedAsOver);
                }
            });
            var concede = Task.Run(async () =>
            {
                go.Wait();
                await facade.ConcedeAsync(facade.Alice.Id);
            });
            go.Set();
            await Task.WhenAll(submit, concede).WaitAsync(Hang);

            if (submitAccepted) accepted++;
            if (landEntered && !submitAccepted) appliedWithoutAcceptance++;
            facade.Alice.HasLost.Should().BeTrue();
            // Once ConcedeAsync has been entered, nothing is accepted from either seat.
            foreach (var (seat, player) in new[] { (facade.AliceAgent(), facade.Alice), (facade.BobAgent(), facade.Bob) })
            {
                FluentActions.Invoking(() => seat.Submit(new PassPriorityCommand { PlayerId = player.Id }))
                    .Should().Throw<InvalidOperationException>().WithMessage("*game is over*");
            }
        }
        appliedWithoutAcceptance.Should().Be(0, "a rejected Submit is never applied");
        (accepted + rejectedAsOver).Should().Be(200, "every racing Submit is either accepted before the concession or rejected as game over");
    }

    [Fact]
    public async Task ConcedeWhileThePriorityPromptIsBeingBuilt_EndsTheGameWithoutAFault()
    {
        // #4176 — the interleaving the race above meets under load, made to
        // happen: Alice's answer is applied, the game builds her next priority
        // prompt, and the concession lands before it is published. ConcedeAsync
        // closes the seats before its first await, so calling it from the seam
        // does what the other thread did.
        var deck = Enumerable.Range(0, 10).Select(_ => (ICard)new Land("Forest")).ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck, deck.ToList());
        var land = new Land("Forest");
        land.SetOwner(facade.Alice); land.SetController(facade.Alice);
        facade.Place(facade.Alice, land, ZoneType.Hand);
        await facade.StartAsync();

        var alice = facade.AliceAgent();
        var conceded = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        alice.AfterPriorityPromptStagedForTest = () => conceded.TrySetResult(facade.ConcedeAsync(facade.Alice.Id));

        alice.Submit(new PlayLandCommand(land.InstanceId) { PlayerId = facade.Alice.Id });
        var concede = await conceded.Task.WaitAsync(Hang);
        await concede.WaitAsync(Hang);

        facade.IsRoundComplete.Should().BeTrue("the game runs to its game-over gate");
        facade.Alice.HasLost.Should().BeTrue();
        alice.HasPending.Should().BeFalse("nobody is asked anything after the concession");
        alice.PendingPayload.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingASeat_WritesNothingAPromptIsBuiltIn(bool everySeat)
    {
        // #4176, the class: a close comes from another thread while the game's
        // flow may be building any prompt, so it clears only what makes the
        // seat answerable. A new field of RemoteAgent is covered here at once.
        var deck = Enumerable.Range(0, 10).Select(_ => (ICard)new Land("Forest")).ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck, deck.ToList());
        var land = new Land("Forest");
        land.SetOwner(facade.Alice); land.SetController(facade.Alice);
        facade.Place(facade.Alice, land, ZoneType.Hand);
        await facade.StartAsync();
        var alice = facade.AliceAgent();
        var fields = typeof(RemoteAgent).GetFields(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var before = fields.ToDictionary(f => f.Name, f => f.GetValue(alice));

        if (everySeat) RemoteAgent.CloseAll([alice, facade.BobAgent()], () => { });
        else alice.Close();

        fields.Where(f => !Equals(f.GetValue(alice), before[f.Name])).Select(f => f.Name)
            .Should().BeEquivalentTo("_pending", "_pendingKinds", "_pendingAbort", "_closed");
    }

    [Fact]
    public async Task AnAnswerAcceptedBeforeTheConcession_ButPickedUpAfterIt_IsDeclinedAndNeverApplied()
    {
        // CR 104.3a — the conceder leaves the game at once. An answer the seat
        // accepted before the close, but which the engine only picks up after
        // it, is replaced by the decline value (pass priority) — the land is
        // never played.
        var deck = Enumerable.Range(0, 10).Select(_ => (ICard)new Land("Forest")).ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck, deck.ToList());
        var land = new Land("Forest");
        land.SetOwner(facade.Alice); land.SetController(facade.Alice);
        facade.Place(facade.Alice, land, ZoneType.Hand);
        var landEntered = false;
        facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, land) && e.ToZone == Majik.Core.Zones.ZoneType.Battlefield) landEntered = true;
        });
        await facade.StartAsync();

        var alice = facade.AliceAgent();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        alice.BeforeAnswerPickupForTest = () => { held.TrySetResult(); return release.Task; };
        alice.HasPending.Should().BeTrue("Alice holds priority with a land in hand");

        alice.Submit(new PlayLandCommand(land.InstanceId) { PlayerId = facade.Alice.Id }); // accepted
        await held.Task.WaitAsync(Hang); // engine held before pickup

        var concede = facade.ConcedeAsync(facade.Alice.Id);
        facade.Alice.HasLost.Should().BeTrue("the concession closed the seats while the answer was held");
        release.TrySetResult();
        await concede.WaitAsync(Hang);
        facade.IsRoundComplete.Should().BeTrue("the engine runs to its game-over gate");

        landEntered.Should().BeFalse("an answer picked up after the concession is replaced by the decline");
        land.Zone.Should().Be(Majik.Core.Zones.ZoneType.Hand);
    }
    [Fact]
    public async Task Concede_WhenTheOpponentHasAlsoLost_IsADraw_AndEachLossIsPublishedOnce()
    {
        // Alice mulligans; the "put cards on the bottom" prompt has no safe
        // decline, so a concession cancels it (the facade's cancellation path).
        // CR 104.4a — if Bob has also lost by then, nobody is left: a draw,
        // not a win for a player who has lost.
        var deck = Enumerable.Range(0, 30).Select(_ => (ICard)new Land("Forest")).ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck, deck.ToList());
        var losses = new List<Guid>();
        using var events = facade.Subscribe(e =>
        {
            if (e.Type == nameof(PlayerLostEvent)) lock (losses) losses.Add(e.Payload is { } p ? PlayerOf(p) : Guid.Empty);
        });
        using var raised = new SemaphoreSlim(0);
        using var prompts = facade.SubscribePrompts(_ => raised.Release());
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 10, rng: new GameRandom(5));
        var alice = facade.AliceAgent();
        var bob = facade.BobAgent();
        var aliceMulliganed = false;
        for (var step = 0; alice.ExpectedCommandKinds?.Contains(typeof(ChooseCardsToBottomCommand)) != true; step++)
        {
            step.Should().BeLessThan(20, "the bottom prompt should arrive after Alice keeps a mulligan");
            if (alice.ExpectedCommandKinds?.Contains(typeof(MulliganCommand)) == true)
            {
                await facade.SubmitAsync(new MulliganCommand(Keep: aliceMulliganed) { PlayerId = facade.Alice.Id }).WaitAsync(Hang);
                aliceMulliganed = true;
            }
            else if (bob.ExpectedCommandKinds?.Contains(typeof(MulliganCommand)) == true)
            {
                await facade.SubmitAsync(new MulliganCommand(Keep: true) { PlayerId = facade.Bob.Id }).WaitAsync(Hang);
            }
            else
            {
                (await raised.WaitAsync(Hang)).Should().BeTrue("the game raises its next prompt");
            }
        }

        // Bob loses in the same window (as an SBA would mark him) — after the
        // concession, before the facade fixes the result.
        facade.BeforeGameResultForTest = () => facade.Bob.MarkLost();
        await facade.ConcedeAsync(facade.Alice.Id).WaitAsync(Hang);

        var result = await facade.FullGameTask!.WaitAsync(Hang);
        result.Winner.Should().BeNull("CR 104.4a — every player has lost: the game is a draw");
        losses.Count(id => id == facade.Alice.Id).Should().Be(1);
        losses.GroupBy(id => id).Should().OnlyContain(g => g.Count() == 1, "PlayerLostEvent at most once per player");
    }

    private static Guid PlayerOf(object payload)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(payload);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        foreach (var name in new[] { "PlayerId", "playerId" })
        {
            if (doc.RootElement.TryGetProperty(name, out var v) && v.TryGetGuid(out var id)) return id;
        }
        return Guid.Empty;
    }

    [Fact]
    public async Task ConcedeAfterTheResultExists_IsANoOp()
    {
        // A two-turn cap ends the game with nobody lost. A concession that
        // lands after the driver returned (here: from inside that window, via
        // the test hook) must not mark the player lost, publish a loss, or
        // change the result or the final snapshot.
        var deck = Enumerable.Range(0, 30).Select(_ => (ICard)new Land("Forest")).ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck, deck.ToList());
        facade.ReplaceAliceAgent(new Majik.Core.Players.Agents.HeuristicBotAgent());
        facade.ReplaceBobAgent(new Majik.Core.Players.Agents.HeuristicBotAgent());
        var losses = 0;
        using var events = facade.Subscribe(e => { if (e.Type == nameof(PlayerLostEvent)) Interlocked.Increment(ref losses); });
        Task? lateConcede = null;
        facade.AfterGameResultForTest = () => lateConcede = facade.ConcedeAsync(facade.Alice.Id);

        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 2, rng: new GameRandom(5));
        var result = await facade.FullGameTask!.WaitAsync(Hang);
        await lateConcede!.WaitAsync(Hang);

        result.Winner.Should().BeNull("the turn cap ended the game before the concession");
        facade.Alice.HasLost.Should().BeFalse();
        losses.Should().Be(0);
        (await Task.Run(() => facade.GetStateFor(facade.Alice.Id)!)).Players
            .Single(p => p.Id == facade.Alice.Id).HasLost.Should().BeFalse();
    }
}
