using System.Text.Json;
using Majik.Bot;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Random;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Server.Matches;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Majik.TestSupport;
using Xunit;

namespace Majik.Server.Tests.Matches;

/// <summary>
/// Tests for <see cref="MatchFacadeBridge"/>. Two layers:
///
/// 1. End-to-end attach/detach against a real <see cref="GameFacade"/>
///    — exercises facade.Subscribe / facade.SubscribePrompts wiring and
///    asserts the bridge's IDisposable subscriptions are released on
///    Detach (no leaked handlers).
///
/// 2. Direct unit tests against <see cref="MatchFacadeBridge.ForwardEvent"/>
///    / <c>ForwardPrompt</c> — driving the routing logic with synthesized
///    DTOs since fabricating engine-emitted DTOs through the public
///    facade surface requires standing up a full game loop.
/// </summary>
public class MatchFacadeBridgeTests
{
    // -----------------------------------------------------------------------
    // Fake hub publisher — captures Publish / PublishPerRecipient calls.
    // -----------------------------------------------------------------------

    private sealed record GroupCall(Guid MatchId, string Event, object Payload);
    private sealed record UserCall(Guid MatchId, string Event, string RecipientSub, object Payload);
    private sealed record ConnectionCall(string ConnectionId, string Event, object Payload);

    private sealed class CaptureHub : IMatchHubPublisher
    {
        public List<GroupCall> Group { get; } = new();
        public List<UserCall> PerRecipient { get; } = new();
        public List<ConnectionCall> Connection { get; } = new();

        // Set by the engine's own thread as the bridge publishes a prompt, so a
        // test that waits for one needs no clock. The bridge buffers a prompt
        // before it publishes it.
        public TaskCompletionSource<PromptDto> FirstPrompt { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<PromptDto> MulliganPrompt { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private TaskCompletionSource _nextPrompt = NewSignal();

        private static TaskCompletionSource NewSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the next prompt is published. Take it
        /// before reading the buffer, so a prompt that lands in between is not
        /// missed.</summary>
        public Task NextPromptPublished() => Volatile.Read(ref _nextPrompt).Task;

        public void Publish(Guid matchId, string @event, object payload) =>
            Group.Add(new GroupCall(matchId, @event, payload));

        public void PublishPerRecipient(
            Guid matchId,
            string @event,
            IReadOnlyList<string> recipientSubs,
            Func<string, object> payloadFor)
        {
            foreach (var sub in recipientSubs)
            {
                if (string.IsNullOrEmpty(sub)) continue;
                var payload = payloadFor(sub);
                PerRecipient.Add(new UserCall(matchId, @event, sub, payload));
                if (@event == "prompt" && payload is PromptDto prompt)
                {
                    FirstPrompt.TrySetResult(prompt);
                    if (prompt.ExpectedKinds.Contains(nameof(MulliganCommand))) MulliganPrompt.TrySetResult(prompt);
                    Interlocked.Exchange(ref _nextPrompt, NewSignal()).TrySetResult();
                }
            }
        }

        public void SendToConnection(string connectionId, string @event, object payload) =>
            Connection.Add(new ConnectionCall(connectionId, @event, payload));
    }

    private static MatchFacadeBridge BuildBridge(CaptureHub hub) =>
        new MatchFacadeBridge(hub, NullLogger<MatchFacadeBridge>.Instance);

    private static EventDto FakeEvent(string type = "TurnStartedEvent") => new(
        EventId: Guid.NewGuid(),
        Type: type,
        At: DateTime.UtcNow,
        Payload: JsonDocument.Parse("""{"hello":"world"}""").RootElement.Clone());

    private static EventDto FakeEvent(string type, string payloadJson) => new(
        EventId: Guid.NewGuid(),
        Type: type,
        At: DateTime.UtcNow,
        Payload: JsonDocument.Parse(payloadJson).RootElement.Clone());

    private static MatchFacadeBridge.PromptRouting DefaultRouting(
        Guid aliceId, Guid bobId,
        string creatorSub = "creator-sub", string opponentSub = "opponent-sub")
        => new(aliceId, bobId, creatorSub, opponentSub);

    // -----------------------------------------------------------------------
    // 1. End-to-end against a real GameFacade
    // -----------------------------------------------------------------------

    private static GameFacade BuildInertFacade()
    {
        // Empty decks: facade is constructed but no game is started, so
        // no engine events fire on their own — we're just exercising the
        // subscribe/unsubscribe contract.
        return GameFacade.Create("Alice", "Bob", new List<ICard>(), new List<ICard>());
    }

    // -----------------------------------------------------------------------
    // Clock-handoff wiring (Slice 1). The bridge fires the handoff callback
    // when the engine's active player changes seats. These focused tests
    // assert it does NOT fire spuriously while the active player is stable.
    // The positive turn-handoff path is covered end-to-end by
    // LayerAgreementInvariantTests.ClockHolder_FollowsEngineActivePlayer.
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // AssertAgreement — dev/test guard. Always present + unit-testable;
    // its CALL SITES are guarded to no-op in Release builds.
    // -----------------------------------------------------------------------

    [Fact]
    public void AssertAgreement_ClockHolderMismatch_Throws()
    {
        var active = Guid.NewGuid();
        var otherSeat = Guid.NewGuid();

        var act = () => MatchFacadeBridge.AssertAgreement(
            activePlayerId: active,
            clockHolderSeatId: otherSeat,
            wirePhase: "PreCombatMain");

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*clock holder*engine active player*");
    }

    [Fact]
    public void AssertAgreement_RawMainPhase_Throws()
    {
        var seat = Guid.NewGuid();

        var act = () => MatchFacadeBridge.AssertAgreement(
            activePlayerId: seat,
            clockHolderSeatId: seat,
            wirePhase: "Main");

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*must be disambiguated*");
    }

    [Fact]
    public void AssertAgreement_InAgreement_DoesNotThrow()
    {
        var seat = Guid.NewGuid();

        var act = () => MatchFacadeBridge.AssertAgreement(
            activePlayerId: seat,
            clockHolderSeatId: seat,
            wirePhase: "PostCombatMain");

        act.Should().NotThrow();
    }

    [Fact]
    public void ForwardEvent_NoActivePlayerChange_DoesNotFireClockHandoff()
    {
        var hub = new CaptureHub();
        var fired = new List<string>();
        var bridge = new MatchFacadeBridge(
            hub, NullLogger<MatchFacadeBridge>.Instance, replay: null,
            onActivePlayerChanged: (_, sub, _, _) => { fired.Add(sub); return Task.CompletedTask; });

        var facade = BuildInertFacade(); // active player stays at Alice (seed)
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);

        var routing = DefaultRouting(facade.Alice.Id, facade.Bob.Id);
        // Forward several events — the inert facade never starts a turn, so
        // ActivePlayerId stays at the seed and no handoff should fire.
        for (var i = 0; i < 5; i++)
        {
            bridge.ForwardEvent(
                matchId,
                new EventEnvelope(FakeEvent("PriorityReceivedEvent"), PerPlayer: null),
                routing);
        }

        fired.Should().BeEmpty("the active player never changed — no clock handoff");
        bridge.ClockHandoffFireCount.Should().Be(0);
    }

    [Fact]
    public void ForwardEvent_NoCallbackWired_IsNoOp()
    {
        // Unit-test construction (no callback) must not throw on the
        // handoff path — it just skips it.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub); // no onActivePlayerChanged
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);

        var routing = DefaultRouting(facade.Alice.Id, facade.Bob.Id);
        var act = () => bridge.ForwardEvent(
            matchId, new EventEnvelope(FakeEvent("TurnStartedEvent"), PerPlayer: null), routing);

        act.Should().NotThrow();
        bridge.ClockHandoffFireCount.Should().Be(0);
    }

    [Fact]
    public void Attach_RegistersMatch_AndDetachReleasesIt()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();

        bridge.IsAttached(matchId).Should().BeFalse();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);
        bridge.IsAttached(matchId).Should().BeTrue();
        bridge.ActiveCount.Should().Be(1);

        bridge.Detach(matchId);
        bridge.IsAttached(matchId).Should().BeFalse();
        bridge.ActiveCount.Should().Be(0);
    }

    [Fact]
    public void Detach_IsIdempotent()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();

        // Detaching a never-attached match must not throw — terminal-
        // state handlers (concede / abandon / timeout) all funnel
        // through Detach, including on matches that never got a facade.
        bridge.Detach(matchId);
        bridge.Detach(matchId);
        bridge.ActiveCount.Should().Be(0);
    }

    [Fact]
    public void Attach_Twice_ReplacesPriorAttachment()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();

        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);

        // Only one active attachment for the match id (the second call
        // tore down the first before installing itself).
        bridge.ActiveCount.Should().Be(1);
        bridge.IsAttached(matchId).Should().BeTrue();
    }

    // -----------------------------------------------------------------------
    // 2. Direct unit tests against ForwardEvent / ForwardPrompt
    // -----------------------------------------------------------------------

    [Fact]
    public void ForwardEvent_PublishesToMatchGroup_OnEventChannel()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var evt = FakeEvent("TurnStartedEvent");
        var envelope = new EventEnvelope(evt, PerPlayer: null);

        bridge.ForwardEvent(matchId, envelope, DefaultRouting(aliceId, bobId));

        hub.Group.Should().ContainSingle();
        hub.Group[0].MatchId.Should().Be(matchId);
        hub.Group[0].Event.Should().Be("event");
        hub.Group[0].Payload.Should().BeSameAs(evt);
        // Envelope.PerPlayer == null → group fan-out, no per-recipient
        // routing on this channel.
        hub.PerRecipient.Should().BeEmpty();
    }

    [Fact]
    public void ForwardEvent_PerPlayerEnvelope_RoutesPerRecipient_NoGroupFanout()
    {
        // CR 706: when the envelope carries per-player variants, each
        // seated sub receives ITS OWN payload via PublishPerRecipient —
        // never the other seat's variant. Group fan-out is bypassed
        // entirely so the unmasked variant can't leak.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();

        var aliceView = FakeEvent("CardDrawnEvent", $$"""{"playerId":"{{aliceId}}","cardName":"Bolt"}""");
        var bobView = FakeEvent("CardDrawnEvent", $$"""{"playerId":"{{aliceId}}","hidden":true}""");
        var publicView = FakeEvent("CardDrawnEvent", $$"""{"playerId":"{{aliceId}}","cardName":"Bolt"}""");

        var envelope = new EventEnvelope(
            publicView,
            new Dictionary<Guid, EventDto> { [aliceId] = aliceView, [bobId] = bobView });

        bridge.ForwardEvent(matchId, envelope, DefaultRouting(aliceId, bobId));

        hub.Group.Should().BeEmpty();
        hub.PerRecipient.Should().HaveCount(2);
        // Creator (Alice's seat) sees the unmasked Alice view.
        var creatorCall = hub.PerRecipient.Single(c => c.RecipientSub == "creator-sub");
        creatorCall.Payload.Should().BeSameAs(aliceView);
        // Opponent (Bob's seat) sees the masked Bob view — never Alice's.
        var opponentCall = hub.PerRecipient.Single(c => c.RecipientSub == "opponent-sub");
        opponentCall.Payload.Should().BeSameAs(bobView);
        opponentCall.Payload.Should().NotBeSameAs(aliceView);
    }

    [Fact]
    public void ForwardEvent_PerPlayerEnvelope_SkipsBotRecipient()
    {
        // Bot seats have no SignalR connection — sending the per-recipient
        // event to "bot:*" is pointless. We must not skip the human seat
        // though, so a bot vs human match still gets the hidden-info
        // event delivered to the human player.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = DefaultRouting(aliceId, bobId, creatorSub: "creator-sub", opponentSub: "bot:archer");

        var aliceView = FakeEvent("CardDrawnEvent", $$"""{"playerId":"{{aliceId}}","cardName":"Bolt"}""");
        var bobView = FakeEvent("CardDrawnEvent", $$"""{"playerId":"{{aliceId}}","hidden":true}""");
        var publicView = aliceView;

        var envelope = new EventEnvelope(
            publicView,
            new Dictionary<Guid, EventDto> { [aliceId] = aliceView, [bobId] = bobView });

        bridge.ForwardEvent(matchId, envelope, routing);

        hub.Group.Should().BeEmpty();
        hub.PerRecipient.Should().ContainSingle();
        hub.PerRecipient[0].RecipientSub.Should().Be("creator-sub");
        hub.PerRecipient[0].Payload.Should().BeSameAs(aliceView);
    }

    [Fact]
    public void ForwardPrompt_AlicePrompt_GoesOnlyToCreator()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");

        var prompt = new PromptDto(Guid.NewGuid(), aliceId, new[] { "PassPriorityCommand" });
        bridge.ForwardPrompt(matchId, prompt, routing);

        hub.PerRecipient.Should().ContainSingle();
        var call = hub.PerRecipient[0];
        call.MatchId.Should().Be(matchId);
        call.Event.Should().Be("prompt");
        call.RecipientSub.Should().Be("creator-sub");
        call.Payload.Should().BeSameAs(prompt);
        // Opponent must not see the prompt.
        hub.PerRecipient.Should().NotContain(c => c.RecipientSub == "opponent-sub");
        hub.Group.Should().BeEmpty();
    }

    [Fact]
    public void ForwardPrompt_BobPrompt_GoesOnlyToOpponent()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");

        var prompt = new PromptDto(Guid.NewGuid(), bobId, new[] { "PassPriorityCommand" });
        bridge.ForwardPrompt(matchId, prompt, routing);

        hub.PerRecipient.Should().ContainSingle();
        hub.PerRecipient[0].RecipientSub.Should().Be("opponent-sub");
        hub.PerRecipient.Should().NotContain(c => c.RecipientSub == "creator-sub");
    }

    [Fact]
    public void ForwardPrompt_UnknownPlayerId_IsDropped()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            Guid.NewGuid(), Guid.NewGuid(), "creator-sub", "opponent-sub");

        var prompt = new PromptDto(Guid.NewGuid(), Guid.NewGuid(), new[] { "PassPriorityCommand" });
        bridge.ForwardPrompt(matchId, prompt, routing);

        // No hub send at all — better silence than spraying the prompt
        // to either seat with no way to verify provenance.
        hub.PerRecipient.Should().BeEmpty();
        hub.Group.Should().BeEmpty();
    }

    [Fact]
    public void ForwardPrompt_BotRecipient_IsSkipped()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "bot:aggro");

        var prompt = new PromptDto(Guid.NewGuid(), bobId, new[] { "PassPriorityCommand" });
        bridge.ForwardPrompt(matchId, prompt, routing);

        // Bot subs have no SignalR connection — the bridge should drop
        // the send rather than create a phantom user-channel call.
        hub.PerRecipient.Should().BeEmpty();
    }

    [Fact]
    public void PromptRouting_ResolvesByPlayerId()
    {
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");

        routing.ResolveRecipientSub(aliceId).Should().Be("creator-sub");
        routing.ResolveRecipientSub(bobId).Should().Be("opponent-sub");
        routing.ResolveRecipientSub(Guid.NewGuid()).Should().BeNull();
    }

    // -----------------------------------------------------------------------
    // 3. Per-recipient prompt buffer + replay-on-join
    //
    // These exercise the late-join race fix: the engine may publish a
    // prompt to the match group BEFORE the targeted player's SignalR
    // connection has joined (most acute on vs-Bot matches, see
    // MatchService.CreateBotMatchAsync). The bridge buffers the most-
    // recent prompt per (matchId, recipientSub) and replays it on
    // JoinMatch.
    // -----------------------------------------------------------------------

    [Fact]
    public void ForwardPrompt_BuffersPromptForLaterReplay()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");
        var prompt = new PromptDto(Guid.NewGuid(), aliceId, new[] { "PassPriorityCommand" });

        bridge.ForwardPrompt(matchId, prompt, routing);

        bridge.BufferedPromptCount.Should().Be(1);
        bridge.PeekBufferedPrompt(matchId, "creator-sub").Should().BeSameAs(prompt);
        bridge.PeekBufferedPrompt(matchId, "opponent-sub").Should().BeNull();
    }

    [Fact]
    public void ForwardPrompt_BotRecipient_IsNotBuffered()
    {
        // Bot seats run in-process — they don't have a SignalR
        // connection that could late-join. Buffering for them would
        // just leak memory until Detach.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "bot:aggro");
        var prompt = new PromptDto(Guid.NewGuid(), bobId, new[] { "PassPriorityCommand" });

        bridge.ForwardPrompt(matchId, prompt, routing);

        bridge.BufferedPromptCount.Should().Be(0);
    }

    [Fact]
    public void ForwardPrompt_NewPromptForSameRecipient_ReplacesBuffered()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");
        var first = new PromptDto(Guid.NewGuid(), aliceId, new[] { "PassPriorityCommand" });
        var second = new PromptDto(Guid.NewGuid(), aliceId, new[] { "MulliganDecisionCommand" });

        bridge.ForwardPrompt(matchId, first, routing);
        bridge.ForwardPrompt(matchId, second, routing);

        bridge.BufferedPromptCount.Should().Be(1);
        bridge.PeekBufferedPrompt(matchId, "creator-sub").Should().BeSameAs(second);
    }

    [Fact]
    public void ReplayPromptIfAny_SendsBufferedPromptToConnection()
    {
        // The core late-join replay path: engine published a prompt to
        // a (then-empty) group, client now joins → bridge re-sends the
        // buffered prompt to JUST that connection.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");
        var prompt = new PromptDto(Guid.NewGuid(), aliceId, new[] { "MulliganDecisionCommand" });

        bridge.ForwardPrompt(matchId, prompt, routing);
        hub.Connection.Should().BeEmpty(); // not sent yet — only buffered + group-published

        bridge.ReplayPromptIfAny(matchId, "creator-sub", "conn-1");

        hub.Connection.Should().ContainSingle();
        var call = hub.Connection[0];
        call.ConnectionId.Should().Be("conn-1");
        call.Event.Should().Be("prompt");
        call.Payload.Should().BeSameAs(prompt);
        // Opponent connection joining must NOT receive the creator's
        // prompt — that would leak turn-timing info AND mis-render UI.
        hub.Connection.Should().NotContain(c => c.ConnectionId != "conn-1");
    }

    [Fact]
    public void ReplayPromptIfAny_NoBuffered_IsNoOp()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);

        bridge.ReplayPromptIfAny(Guid.NewGuid(), "creator-sub", "conn-1");

        hub.Connection.Should().BeEmpty();
    }

    [Fact]
    public void ReplayPromptIfAny_NotForOtherRecipient()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");
        var prompt = new PromptDto(Guid.NewGuid(), aliceId, new[] { "MulliganDecisionCommand" });

        bridge.ForwardPrompt(matchId, prompt, routing);

        // The opponent joining a match where ONLY the creator has a
        // buffered prompt must not receive that prompt.
        bridge.ReplayPromptIfAny(matchId, "opponent-sub", "conn-opp");
        hub.Connection.Should().BeEmpty();
    }

    [Fact]
    public void AckPrompt_ClearsBuffer_NoReplayAfter()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");
        var prompt = new PromptDto(Guid.NewGuid(), aliceId, new[] { "PassPriorityCommand" });

        bridge.ForwardPrompt(matchId, prompt, routing);
        bridge.AckPrompt(matchId, "creator-sub");

        bridge.PeekBufferedPrompt(matchId, "creator-sub").Should().BeNull();

        // A late-joining connection from the same recipient must NOT
        // receive the acked prompt.
        bridge.ReplayPromptIfAny(matchId, "creator-sub", "conn-1");
        hub.Connection.Should().BeEmpty();
    }

    [Fact]
    public void AckPrompt_WithResolvedPrompt_DoesNotClobberFreshSameSeatPrompt()
    {
        // Unit-level lock on the field-wedge fix: when AckPrompt is handed the
        // prompt it resolved but the buffer has since been REPLACED by a fresh
        // same-seat prompt (ForwardPrompt during SubmitAsync), the fresh prompt
        // must survive — only an exact-identity match is cleared.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");

        var resolved = new PromptDto(Guid.NewGuid(), aliceId, new[] { "PassPriorityCommand" });
        var fresh = new PromptDto(Guid.NewGuid(), aliceId, new[] { "DeclareBlockersCommand" });

        bridge.ForwardPrompt(matchId, resolved, routing); // engine raised + buffered
        bridge.ForwardPrompt(matchId, fresh, routing);    // SubmitAsync raised the NEXT one

        // MatchService acks the prompt it RESOLVED (resolved), not the fresh one.
        bridge.AckPrompt(matchId, "creator-sub", resolved);

        bridge.PeekBufferedPrompt(matchId, "creator-sub").Should().BeSameAs(fresh,
            "AckPrompt must clear only the exact prompt it resolved; the freshly " +
            "raised same-seat prompt must survive for a reconnecting client");

        bridge.ReplayPromptIfAny(matchId, "creator-sub", "conn-1");
        hub.Connection.Should().ContainSingle(c => c.ConnectionId == "conn-1");
        ((PromptDto)hub.Connection[0].Payload).Should().BeSameAs(fresh);
    }

    [Fact]
    public void AckPrompt_WithResolvedPrompt_ClearsWhenBufferIsThatPrompt()
    {
        // The complementary case: no fresh same-seat follow-up was raised, so the
        // buffer still holds the resolved prompt — it MUST be cleared so a rejoin
        // doesn't replay an already-answered prompt.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "opponent-sub");

        var resolved = new PromptDto(Guid.NewGuid(), aliceId, new[] { "PassPriorityCommand" });
        bridge.ForwardPrompt(matchId, resolved, routing);

        bridge.AckPrompt(matchId, "creator-sub", resolved);

        bridge.PeekBufferedPrompt(matchId, "creator-sub").Should().BeNull(
            "an answered prompt with no fresh follow-up must be cleared so a " +
            "rejoin does not replay it");
    }

    [Fact]
    public void AckPrompt_IsIdempotent_AndIgnoresBot()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();

        // No-throw on unknown recipient (concurrent Detach race).
        bridge.AckPrompt(matchId, "creator-sub");
        bridge.AckPrompt(matchId, "creator-sub");

        // Bot recipient is a no-op — we never buffer for them.
        bridge.AckPrompt(matchId, "bot:aggro");

        bridge.BufferedPromptCount.Should().Be(0);
    }

    [Fact]
    public void Detach_ClearsAllBufferedPromptsForMatch()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchA = Guid.NewGuid();
        var matchB = Guid.NewGuid();
        var aliceA = Guid.NewGuid();
        var bobA = Guid.NewGuid();
        var aliceB = Guid.NewGuid();
        var bobB = Guid.NewGuid();
        var routingA = new MatchFacadeBridge.PromptRouting(
            aliceA, bobA, "creator-A", "opponent-A");
        var routingB = new MatchFacadeBridge.PromptRouting(
            aliceB, bobB, "creator-B", "opponent-B");

        bridge.ForwardPrompt(matchA, new PromptDto(Guid.NewGuid(), aliceA, new[] { "PassPriorityCommand" }), routingA);
        bridge.ForwardPrompt(matchA, new PromptDto(Guid.NewGuid(), bobA, new[] { "PassPriorityCommand" }), routingA);
        bridge.ForwardPrompt(matchB, new PromptDto(Guid.NewGuid(), aliceB, new[] { "PassPriorityCommand" }), routingB);

        bridge.BufferedPromptCount.Should().Be(3);

        bridge.Detach(matchA);

        // Only matchA's entries are gone — matchB is untouched.
        bridge.BufferedPromptCount.Should().Be(1);
        bridge.PeekBufferedPrompt(matchA, "creator-A").Should().BeNull();
        bridge.PeekBufferedPrompt(matchA, "opponent-A").Should().BeNull();
        bridge.PeekBufferedPrompt(matchB, "creator-B").Should().NotBeNull();
    }

    [Fact]
    public void EndToEnd_RaceFix_PromptPublishedBeforeJoin_ReplaysOnJoin()
    {
        // Simulate the CreateBotMatchAsync race directly:
        //   1. Engine emits prompt → ForwardPrompt fans out to the
        //      (empty) match group AND buffers per-recipient.
        //   2. Client navigates to /match/:id, hub.JoinMatch fires,
        //      bridge.ReplayPromptIfAny pushes the buffered prompt to
        //      the new connection on the "prompt" channel.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = new MatchFacadeBridge.PromptRouting(
            aliceId, bobId, "creator-sub", "bot:aggro");

        // (1) The bot match has just started. Engine publishes the
        //     creator's opening-hand mulligan prompt; group fan-out hits
        //     zero connections.
        var openingMulligan = new PromptDto(Guid.NewGuid(), aliceId, new[] { "MulliganDecisionCommand" });
        bridge.ForwardPrompt(matchId, openingMulligan, routing);
        hub.PerRecipient.Should().ContainSingle();
        hub.Connection.Should().BeEmpty();

        // (2) The client connects and calls JoinMatch — the hub looks
        //     up any buffered prompt for the new connection's sub.
        bridge.ReplayPromptIfAny(matchId, "creator-sub", "late-join-conn");

        hub.Connection.Should().ContainSingle();
        hub.Connection[0].ConnectionId.Should().Be("late-join-conn");
        hub.Connection[0].Event.Should().Be("prompt");
        hub.Connection[0].Payload.Should().BeSameAs(openingMulligan);
    }

    // -----------------------------------------------------------------------
    // Replay buffer wiring
    //
    // The bridge is the engine→hub seam; the replay buffer hangs off
    // ForwardEvent + Detach so the live broadcast and the replay log
    // share a single capture point. Tests here verify the side-channel
    // doesn't perturb the live broadcast and that Detach seals the log.
    // -----------------------------------------------------------------------

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow { get; private set; } =
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    private static MatchFacadeBridge BuildBridgeWithReplay(CaptureHub hub, out MatchReplayBuffer replay)
    {
        replay = new MatchReplayBuffer(new FixedClock(), NullLogger<MatchReplayBuffer>.Instance);
        return new MatchFacadeBridge(hub, NullLogger<MatchFacadeBridge>.Instance, replay);
    }

    [Fact]
    public void ForwardEvent_AlsoCapturesToReplayBuffer()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithReplay(hub, out var replay);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var evt = FakeEvent("CardDrawnEvent");
        var envelope = new EventEnvelope(evt, PerPlayer: null);

        bridge.ForwardEvent(matchId, envelope, DefaultRouting(aliceId, bobId));

        // Live broadcast unchanged — replay capture is a side-channel.
        hub.Group.Should().ContainSingle();
        hub.Group[0].Payload.Should().BeSameAs(evt);

        // And the same EventDto is now in the replay log.
        var dto = replay.GetReplay(matchId);
        dto.Should().NotBeNull();
        dto!.EntryCount.Should().Be(1);
        dto.Entries[0].Kind.Should().Be(ReplayEntry.KindEvent);
        dto.Entries[0].Event.Should().BeSameAs(evt);
        dto.SealedAt.Should().BeNull();
    }

    [Fact]
    public void Detach_SealsReplayBuffer()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithReplay(hub, out var replay);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var routing = DefaultRouting(aliceId, bobId);

        bridge.ForwardEvent(matchId, new EventEnvelope(FakeEvent("TurnStartedEvent"), PerPlayer: null), routing);
        replay.GetReplay(matchId)!.SealedAt.Should().BeNull();

        bridge.Detach(matchId);

        var dto = replay.GetReplay(matchId)!;
        dto.SealedAt.Should().NotBeNull("Detach seals the buffer so finished matches stop accepting writes");

        // Writes after Detach are dropped from the replay log.
        bridge.ForwardEvent(matchId, new EventEnvelope(FakeEvent("LateEvent"), PerPlayer: null), routing);
        replay.GetReplay(matchId)!.EntryCount.Should().Be(1);
    }

    // -----------------------------------------------------------------------
    // 4. Snapshot-on-join replay (Slice 4b #1/#2)
    //
    // A viewer who joins AFTER the engine has emitted early events (opening
    // draws, mulligan) must still recover authoritative state. On JoinMatch
    // the bridge pushes the current per-viewer GameStateDto to JUST the
    // joining connection on the "state" channel — masked per CR 706.
    // -----------------------------------------------------------------------

    [Fact]
    public void ReplaySnapshotIfAny_PushesPerViewerSnapshotToConnection()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);

        bridge.ReplaySnapshotIfAny(matchId, "creator-sub", "conn-creator");

        hub.Connection.Should().ContainSingle();
        var call = hub.Connection[0];
        call.ConnectionId.Should().Be("conn-creator");
        call.Event.Should().Be("state");
        var snapshot = call.Payload.Should().BeOfType<GameStateDto>().Subject;
        // Creator → Alice convention: the per-viewer snapshot self-identifies
        // as Alice's seat.
        snapshot.YouPlayerId.Should().Be(facade.Alice.Id);
    }

    [Fact]
    public void ReplaySnapshotIfAny_OpponentGetsBobScopedSnapshot_NotSpectator()
    {
        // CR 706: the joining OPPONENT receives the per-viewer (Bob-scoped)
        // snapshot, NOT the full-reveal spectator view. The differentiator
        // is YouPlayerId — the spectator view (GetState) has it null; the
        // per-viewer view (GetStateFor) stamps the viewer's own seat id. A
        // Bob-scoped snapshot masks Alice's hidden zones exactly as
        // GetGameStateAsync does (StateSnapshotter applies the masking).
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);

        bridge.ReplaySnapshotIfAny(matchId, "opponent-sub", "conn-opp");

        hub.Connection.Should().ContainSingle();
        var snapshot = (GameStateDto)hub.Connection[0].Payload;
        snapshot.YouPlayerId.Should().Be(facade.Bob.Id,
            "opponent maps to Bob and the snapshot must be Bob-scoped (GetStateFor), " +
            "never the full-reveal spectator view (GetState → YouPlayerId null)");
    }

    [Fact]
    public void ReplaySnapshotIfAny_GameNotStarted_NoFacade_IsNoOp()
    {
        // Still Rolling: no facade attached for this match. The snapshot
        // push is simply skipped — no error, no send (#2).
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);

        var act = () => bridge.ReplaySnapshotIfAny(Guid.NewGuid(), "creator-sub", "conn-1");

        act.Should().NotThrow();
        hub.Connection.Should().BeEmpty();
    }

    [Fact]
    public void ReplaySnapshotIfAny_BotRecipient_IsSkipped()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "bot:aggro", facade);

        bridge.ReplaySnapshotIfAny(matchId, "bot:aggro", "conn-bot");

        // Bot seats have no SignalR connection — nothing to push.
        hub.Connection.Should().BeEmpty();
    }

    [Fact]
    public void ReplaySnapshotIfAny_UnknownRecipient_IsNoOp()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);

        // A sub that maps to neither seat → no snapshot to scope.
        bridge.ReplaySnapshotIfAny(matchId, "stranger-sub", "conn-x");

        hub.Connection.Should().BeEmpty();
    }

    // -----------------------------------------------------------------------
    // 5. Prod-safe desync observability (Slice 4b #3)
    //
    // The DEBUG-only AssertAgreement throws; the prod observer logs a
    // WARNING + bumps a counter and NEVER throws. Driven synthetically here
    // (clock-holder mismatch + raw "Main") per the Slice 4b test plan.
    // -----------------------------------------------------------------------

    [Fact]
    public void ObserveDesync_ClockHolderMismatch_BumpsCounter_DoesNotThrow()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var active = Guid.NewGuid();
        var otherSeat = Guid.NewGuid();

        var act = () => bridge.ObserveDesync(matchId, active, otherSeat, wirePhase: "PreCombatMain");

        act.Should().NotThrow("prod observer must never throw — diagnostics, not abort");
        bridge.DesyncWarningCount.Should().Be(1);
    }

    [Fact]
    public void ObserveDesync_RawMain_BumpsCounter_DoesNotThrow()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var seat = Guid.NewGuid();

        var act = () => bridge.ObserveDesync(matchId, seat, seat, wirePhase: "Main");

        act.Should().NotThrow();
        bridge.DesyncWarningCount.Should().Be(1);
    }

    [Fact]
    public void ObserveDesync_InAgreement_NoCounterBump()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var seat = Guid.NewGuid();

        bridge.ObserveDesync(Guid.NewGuid(), seat, seat, wirePhase: "PostCombatMain");

        bridge.DesyncWarningCount.Should().Be(0,
            "no violation → no counter bump");
    }

    [Fact]
    public void ObserveDesync_BothViolations_CountsBoth()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var active = Guid.NewGuid();
        var otherSeat = Guid.NewGuid();

        // Clock-holder mismatch AND raw "Main" in a single observation.
        bridge.ObserveDesync(matchId, active, otherSeat, wirePhase: "Main");

        bridge.DesyncWarningCount.Should().Be(2);
    }

    [Fact]
    public void ObserveDesync_RepeatedViolations_CounterUnthrottled()
    {
        // The counter reflects the TRUE violation volume even though the
        // WARNING log is rate-limited per (matchId, kind).
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var active = Guid.NewGuid();
        var otherSeat = Guid.NewGuid();

        for (var i = 0; i < 5; i++)
        {
            bridge.ObserveDesync(matchId, active, otherSeat, wirePhase: "PreCombatMain");
        }

        bridge.DesyncWarningCount.Should().Be(5);
    }

    [Fact]
    public void ForwardEvent_RawMainOnWire_TripsDesyncObserver()
    {
        // Live path: a StepStartedEvent carrying the raw "Main" label
        // reaching ForwardEvent must trip the prod observer (counter bump)
        // WITHOUT throwing — even though ForwardEvent runs in a path where a
        // throw would be swallowed.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);
        var routing = DefaultRouting(facade.Alice.Id, facade.Bob.Id);

        var rawMain = FakeEvent("StepStartedEvent", """{"step":"Main"}""");
        var act = () => bridge.ForwardEvent(matchId, new EventEnvelope(rawMain, PerPlayer: null), routing);

        act.Should().NotThrow();
        bridge.DesyncWarningCount.Should().BeGreaterThan(0,
            "a raw CR 505 'Main' on the wire is an operational desync");
        // Live broadcast still happens — the observer is a side-channel.
        hub.Group.Should().ContainSingle();
    }

    [Fact]
    public void ForwardEvent_DisambiguatedPhase_DoesNotTripObserver()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);
        var routing = DefaultRouting(facade.Alice.Id, facade.Bob.Id);

        var goodPhase = FakeEvent("StepStartedEvent", """{"step":"PreCombatMain"}""");
        bridge.ForwardEvent(matchId, new EventEnvelope(goodPhase, PerPlayer: null), routing);

        bridge.DesyncWarningCount.Should().Be(0,
            "a disambiguated phase label is not a desync; the inert facade's " +
            "active player matches the bridge's (unseeded) clock holder");
    }

    // -----------------------------------------------------------------------
    // 6. Engine-wedge watchdog wiring (W5)
    //
    // The bridge arms a no-progress watchdog on Attach, Bumps it on every
    // engine-progress signal (ForwardEvent / ForwardPrompt / bot-thinking via
    // the public Bump), Cancels it on Detach, and on a watchdog fire classifies
    // Fault vs Hang and reports via the onEngineErrored callback.
    //
    // The watchdog ITSELF is exercised at the bridge level (Attach→Bump resets,
    // Detach cancels). The wedge CLASSIFICATION is unit-tested directly against
    // the pure ClassifyWedge seam, because the bridge's end-to-end harness can't
    // hand the bridge a real GameFacade with a controllable FullGameTask.
    // -----------------------------------------------------------------------

    private sealed record EngineErrorCall(Guid MatchId, EngineFaultReason Reason, Exception? Fault);

    /// <summary>The clock the watchdog under test runs on, and each of its
    /// timers' runs. Nothing waits for time to pass (#5136): a test moves
    /// <see cref="Time"/> and waits for the runs it moved it past.</summary>
    private sealed class WatchdogClock
    {
        public FakeTimeProvider Time { get; } = new();
        private readonly List<Task> _runs = new();

        public void Record(Task run) { lock (_runs) _runs.Add(run); }

        /// <summary>The timers started so far.</summary>
        public Task[] Runs { get { lock (_runs) return _runs.ToArray(); } }

        /// <summary>Move the clock by <paramref name="by"/> and wait for every
        /// timer started before it to end: fired and done, replaced or cancelled.
        /// Only call it when each of them ends that way.</summary>
        public async Task AdvanceAndSettleAsync(TimeSpan by)
        {
            // Taken first: a timer that fires may arm a new one, which this
            // advance does not reach.
            var runs = Runs;
            Time.Advance(by);
            await Task.WhenAll(runs).WaitAsync(HangGuard.Bound);
        }
    }

    private static MatchFacadeBridge BuildBridgeWithWatchdog(
        CaptureHub hub,
        TimeSpan timeout,
        out List<EngineErrorCall> errors,
        out TaskCompletionSource<EngineErrorCall> firstError,
        out WatchdogClock clock)
    {
        var captured = new List<EngineErrorCall>();
        var tcs = new TaskCompletionSource<EngineErrorCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        errors = captured;
        firstError = tcs;
        var watchdogClock = new WatchdogClock();
        clock = watchdogClock;
        var watchdog = new MatchEngineWatchdog(
            NullLogger<MatchEngineWatchdog>.Instance, timeout, watchdogClock.Time)
        {
            TimerStartedForTest = watchdogClock.Record,
        };
        return new MatchFacadeBridge(
            hub, NullLogger<MatchFacadeBridge>.Instance, replay: null,
            onActivePlayerChanged: null,
            watchdog: watchdog,
            onEngineErrored: (matchId, reason, fault, _) =>
            {
                var call = new EngineErrorCall(matchId, reason, fault);
                lock (captured) captured.Add(call);
                tcs.TrySetResult(call);
                return Task.CompletedTask;
            });
    }

    [Fact]
    public async Task Watchdog_RepeatedForwardEvent_BumpsAndNeverFires()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithWatchdog(
            hub, TimeSpan.FromMilliseconds(120), out var errors, out _, out var clock);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();
        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);
        var routing = DefaultRouting(facade.Alice.Id, facade.Bob.Id);

        // Forward events faster than the timeout several times — each one
        // bumps the watchdog, so it must never fire.
        for (var i = 0; i < 5; i++)
        {
            clock.Time.Advance(TimeSpan.FromMilliseconds(40));
            bridge.ForwardEvent(
                matchId, new EventEnvelope(FakeEvent("StepStartedEvent"), PerPlayer: null), routing);
        }

        errors.Should().BeEmpty("bumps faster than the timeout keep resetting the watchdog");

        // Detach ends the timer still armed, and so every timer the bumps
        // replaced and this one: none is left running after the test ends.
        bridge.Detach(matchId);
        await Task.WhenAll(clock.Runs).WaitAsync(HangGuard.Bound);
        errors.Should().BeEmpty();
        // The inert facade reports no wedge even when the watchdog fires (it
        // only arms itself again), so errors alone cannot show it never fired:
        // a fire would leave a timer beyond the Attach's and the five bumps'.
        clock.Runs.Should().HaveCount(6, "Attach armed one timer and each bump replaced it; none fired and re-armed");
    }

    [Fact]
    public async Task Watchdog_DetachCancels_OnEngineErroredNeverFires()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithWatchdog(
            hub, TimeSpan.FromMilliseconds(80), out var errors, out _, out var clock);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();

        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);
        bridge.Detach(matchId);

        // Move the clock well past the timeout — Detach cancelled the watchdog.
        await clock.AdvanceAndSettleAsync(TimeSpan.FromMilliseconds(250));
        clock.Runs.Should().ContainSingle("Detach ended the only timer, and nothing re-armed one");
        errors.Should().BeEmpty("Detach cancels the watchdog before it can fire");
    }

    [Fact]
    public void Watchdog_NotWired_AllProgressSignalsAreNoOp()
    {
        // The default bridge (no watchdog) must not throw on any progress
        // signal — Bump is a best-effort no-op when unarmed/unwired.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var routing = DefaultRouting(Guid.NewGuid(), Guid.NewGuid());

        var act = () =>
        {
            bridge.Bump(matchId);
            bridge.ForwardEvent(matchId, new EventEnvelope(FakeEvent("X"), PerPlayer: null), routing);
            bridge.ForwardPrompt(matchId, new PromptDto(Guid.NewGuid(), routing.AliceId, new[] { "PassPriorityCommand" }), routing);
            bridge.Detach(matchId);
        };
        act.Should().NotThrow();
    }

    [Fact]
    public void ClassifyWedge_FaultedLoopTask_ReturnsFaultWithInnerException()
    {
        var inner = new InvalidOperationException("card factory blew up mid-progression");
        var faulted = Task.FromException(inner);

        var (reason, fault) = MatchFacadeBridge.ClassifyWedge(faulted, humanPromptPending: false);

        reason.Should().Be(EngineFaultReason.Fault);
        fault.Should().BeSameAs(inner, "the inner (base) exception is threaded through for server-side logging");
    }

    [Fact]
    public void ClassifyWedge_RunningLoop_NoHumanPrompt_ReturnsHang()
    {
        // A never-completing task models the loop still running (a bot
        // decision that never returned).
        var running = new TaskCompletionSource().Task;

        var (reason, fault) = MatchFacadeBridge.ClassifyWedge(running, humanPromptPending: false);

        reason.Should().Be(EngineFaultReason.Hang);
        fault.Should().BeNull();
    }

    [Fact]
    public void ClassifyWedge_RunningLoop_HumanPromptPending_NotAWedge()
    {
        // The match is legitimately waiting on a human — that's the timeout
        // scheduler's domain, NOT a wedge.
        var running = new TaskCompletionSource().Task;

        var (reason, fault) = MatchFacadeBridge.ClassifyWedge(running, humanPromptPending: true);

        reason.Should().BeNull();
        fault.Should().BeNull();
    }

    [Fact]
    public void ClassifyWedge_LoopCompletedNormally_NotAWedge()
    {
        var completed = Task.FromResult(0);

        var (reason, fault) = MatchFacadeBridge.ClassifyWedge(completed, humanPromptPending: false);

        reason.Should().BeNull("a cleanly-finished loop is not a wedge");
        fault.Should().BeNull();
    }

    [Fact]
    public void ClassifyWedge_NoLoopTask_NotAWedge()
    {
        // FullGameTask is null on an inert facade (StartFullGameAsync never
        // called) — never report.
        var (reason, fault) = MatchFacadeBridge.ClassifyWedge(loopTask: null, humanPromptPending: false);

        reason.Should().BeNull();
        fault.Should().BeNull();
    }

    [Fact]
    public async Task Watchdog_FiresWithInertFacade_NoLoopTask_IsNotReportedAsWedge()
    {
        // End-to-end: an inert facade has FullGameTask == null, so when the
        // watchdog fires the classifier finds no wedge and does NOT report.
        // (This is the genuine "not a wedge" path at the bridge level; the
        // Fault/Hang positive paths are covered by ClassifyWedge unit tests.)
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithWatchdog(
            hub, TimeSpan.FromMilliseconds(80), out var errors, out _, out var clock);
        var facade = BuildInertFacade();
        var matchId = Guid.NewGuid();

        bridge.Attach(matchId, "creator-sub", "opponent-sub", facade);

        // Move the clock past the timeout so the watchdog fires + classifies.
        await clock.AdvanceAndSettleAsync(TimeSpan.FromMilliseconds(250));
        clock.Runs.Should().HaveCount(2, "the watchdog fired and, finding no wedge, armed itself again");
        errors.Should().BeEmpty("FullGameTask is null on an inert facade → not a wedge");

        bridge.Detach(matchId);
    }

    // -----------------------------------------------------------------------
    // 7. Loop-supervision fault continuation (W6)
    //
    // SuperviseLoop attaches a fault continuation to the fire-and-forget
    // game-loop task. A faulted loop must be surfaced PROMPTLY via the same
    // onEngineErrored callback the watchdog (Hang) uses — both converge on the
    // OnEngineErrorAsync arbiter. A loop that completes normally must NOT be
    // reported.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task SuperviseLoop_FaultedTask_ReportsFaultWithBaseException()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithWatchdog(
            hub, HangGuard.Bound, out var errors, out var firstError, out _);
        var matchId = Guid.NewGuid();
        var boom = new InvalidOperationException("boom");

        bridge.SuperviseLoop(matchId, Task.FromException(boom));

        // Bounded wait for the async continuation → report path.
        // Generous for a loaded CI runner (#3581); completes as soon as it reports.
        var call = await firstError.Task.WaitAsync(HangGuard.Bound);

        call.MatchId.Should().Be(matchId);
        call.Reason.Should().Be(EngineFaultReason.Fault);
        call.Fault.Should().BeSameAs(boom, "the base exception is threaded through to onEngineErrored");
        errors.Should().HaveCount(1, "a single faulted loop reports exactly once");
    }

    [Fact]
    public async Task SuperviseLoop_CompletedTask_DoesNotReport()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithWatchdog(
            hub, HangGuard.Bound, out var errors, out _, out _);
        var matchId = Guid.NewGuid();

        // The continuation has run when this returns; it must NOT report.
        await bridge.Supervise(matchId, Task.CompletedTask).WaitAsync(HangGuard.Bound);
        errors.Should().BeEmpty("a loop that completes normally is not an engine error");
    }

    [Fact]
    public async Task SuperviseLoop_FaultedTask_NoCallbackWired_DoesNotThrow()
    {
        // Before W7 DI wiring, onEngineErrored may be null. SuperviseLoop must
        // still be safe — the continuation logs and never throws.
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub); // no watchdog, no onEngineErrored
        var matchId = Guid.NewGuid();

        var act = () => bridge.SuperviseLoop(matchId, Task.FromException(new InvalidOperationException("boom")));
        act.Should().NotThrow();

        // The continuation runs asynchronously; its end is the proof that it
        // logged and threw nothing.
        var supervised = bridge.Supervise(matchId, Task.FromException(new InvalidOperationException("boom")));
        await supervised.WaitAsync(HangGuard.Bound);
        supervised.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task SuperviseLoop_NullTask_IsNoOp()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridgeWithWatchdog(
            hub, HangGuard.Bound, out var errors, out _, out _);

        var act = () => bridge.SuperviseLoop(Guid.NewGuid(), loopTask: null!);
        act.Should().NotThrow();

        bridge.Supervise(Guid.NewGuid(), loopTask: null!).IsCompletedSuccessfully
            .Should().BeTrue("there is no continuation to wait for");
        errors.Should().BeEmpty();
    }

    [Fact]
    public void Bridge_WithoutReplayBuffer_StillWorks()
    {
        // Buffer is optional — old call sites (and tests) construct
        // the bridge without it. Live broadcast must continue.
        var hub = new CaptureHub();
        var bridge = new MatchFacadeBridge(hub, NullLogger<MatchFacadeBridge>.Instance, replay: null);
        var matchId = Guid.NewGuid();
        var routing = DefaultRouting(Guid.NewGuid(), Guid.NewGuid());

        var act = () =>
        {
            bridge.ForwardEvent(matchId, new EventEnvelope(FakeEvent("X"), PerPlayer: null), routing);
            bridge.Detach(matchId);
        };
        act.Should().NotThrow();
        hub.Group.Should().ContainSingle();
    }

    // -----------------------------------------------------------------------
    // REGRESSION: AckPrompt must not destroy the FRESHLY-RAISED prompt.
    //
    // Field wedge (match 9ea6f60a / GameId 845d0800): the engine raised a
    // DeclareBlockers decision for the HUMAN, the client showed "no active
    // prompt", the human could only Pass (rejected: "Engine expected
    // DeclareBlockersCommand, got PassPriorityCommand"), and the match hung.
    //
    // ROOT CAUSE: MatchService.ExecuteCommandOnLocalFacadeAsync does
    //     await facade.SubmitAsync(command);   // (A)
    //     _facadeBridge.AckPrompt(matchId, callerSub);   // (B)
    // GameFacade.SubmitAsync does NOT return until the engine has reached the
    // NEXT prompt and PulsePromptSignal fired. When that next prompt is for the
    // SAME seat (human passes -> bot acts -> engine immediately needs the
    // human's blockers decision), the SubscribePrompts->ForwardPrompt handler
    // BUFFERS the new prompt during (A). Then (B) AckPrompt unconditionally
    // clears the buffered prompt for that recipient -- destroying the NEW one,
    // not the resolved OLD one. A client that reconnects (SignalR auto-reconnect
    // -> JoinMatch -> ReplayPromptIfAny) then finds an empty buffer: "no active
    // prompt", forever.
    //
    // This test drives the prod ordering against a REAL facade + bridge and
    // asserts a reconnecting client still receives the freshly-raised prompt.
    // -----------------------------------------------------------------------
    [Fact]
    public async Task SubmitThenAck_FreshSameSeatPrompt_SurvivesForReconnect()
    {
        var repo = new EmbeddedCardRepository();
        var aliceDeck = new List<ICard>();
        for (var i = 0; i < 40; i++) aliceDeck.Add(new Land("Forest"));
        var bobDeck = new List<ICard>();
        for (var i = 0; i < 40; i++) bobDeck.Add(new Land("Island"));

        const int seed = 4242;
        using var idScope = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var facade = GameFacade.Create("Alice", "Bob", aliceDeck, bobDeck, cardRepo: repo);
        // Bob is a bot so only the HUMAN (Alice) seat is wire-driven, exactly
        // like a human-vs-bot match.
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Midrange")));

        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        const string creatorSub = "creator-sub";
        bridge.Attach(matchId, creatorSub, "bot:midrange", facade);

        await facade.StartFullGameAsync(
            firstPlayerSlot: 0, maxTurns: 2,
            rng: new GameRandom(seed), logicalClock: new LogicalClock());
        var game = facade.FullGameTask!;

        // Mirror MatchService.ExecuteCommandOnLocalFacadeAsync ordering exactly:
        // SubmitAsync (A) waits for the engine to reach the next prompt, then
        // AckPrompt (B) runs. Drive Alice's seat passively until the buffer ends
        // up holding a same-seat prompt that survives (or is wrongly destroyed
        // by) the Ack.
        PromptDto? lastAlicePrompt = null;
        var creatorSeen = false;
        for (var step = 0; step < 200 && !game.IsCompleted; step++)
        {
            // Read the buffered prompt for the creator (what a reconnect would
            // replay). The engine has, by SubmitAsync's contract, already raised
            // the next prompt before the prior SubmitAsync returned.
            var buffered = bridge.PeekBufferedPrompt(matchId, creatorSub);
            if (buffered == null)
            {
                // No prompt currently owed to the human: the engine is on a
                // bot's turn, and it ends by prompting Alice or finishing the
                // game (Bob is a bot). Wait for whichever comes first.
                while (buffered == null && !game.IsCompleted)
                {
                    var published = hub.NextPromptPublished();   // before the read
                    buffered = bridge.PeekBufferedPrompt(matchId, creatorSub);
                    if (buffered == null && !game.IsCompleted)
                        await Task.WhenAny(game, published).WaitAsync(HangGuard.Bound);
                }
                if (buffered == null) break;   // the game ended owing Alice nothing
            }

            creatorSeen = true;
            lastAlicePrompt = buffered;

            // Mirror MatchService: capture the prompt being resolved BEFORE submit.
            var resolved = bridge.PeekBufferedPrompt(matchId, creatorSub);

            var cmd = RespondPassive(buffered) with { PlayerId = facade.Alice.Id };
            try { await facade.SubmitAsync(cmd); }   // (A)
            catch { break; }

            // After (A) the engine has reached the next prompt. If it was raised
            // for ALICE again, ForwardPrompt has re-buffered it. (B) then runs —
            // acking ONLY the prompt we resolved (identity), per the fix.
            var bufferedAfterSubmit = bridge.PeekBufferedPrompt(matchId, creatorSub);
            bridge.AckPrompt(matchId, creatorSub, resolved);   // (B)

            if (bufferedAfterSubmit != null && bufferedAfterSubmit != buffered)
            {
                // The decisive moment: SubmitAsync raised a NEW same-seat prompt
                // and buffered it. A reconnecting client must still be able to
                // replay it after the Ack.
                bridge.ReplayPromptIfAny(matchId, creatorSub, "reconnect-conn");

                hub.Connection.Should().Contain(
                    c => c.ConnectionId == "reconnect-conn" && c.Event == "prompt",
                    "AckPrompt(B) runs AFTER SubmitAsync(A) has already buffered the " +
                    "engine's NEXT same-seat prompt; clearing the buffer here destroys " +
                    "the FRESH prompt, so a reconnecting human sees 'no active prompt' " +
                    "forever (field wedge match 9ea6f60a)");
                return; // reproduced + asserted
            }
        }

        creatorSeen.Should().BeTrue("the human seat must have been owed at least one prompt");
        // If we never hit a same-seat follow-up this seed, the regression window
        // wasn't reached; the assertion above is the load-bearing one.
    }

    // -----------------------------------------------------------------------
    // REGRESSION (turn-1 field wedge — matches 74fb3159 / 18f2f499): two prod
    // matches hung with NO progress at Turn 1 PreCombatMain (watchdog aborted,
    // no exception). Same root cause as the declare-blockers wedge above, just
    // triggered at the START of the game by the MULLIGAN KEEP:
    //
    //   1. Engine's FIRST prompt to the human (Alice) is the opening MULLIGAN
    //      decision. ForwardPrompt buffers it.
    //   2. Human KEEPs -> MatchService submits MulliganCommand(Keep:true).
    //      GameFacade.SubmitAsync does not return until the engine reaches the
    //      NEXT prompt, which (Alice on the play) is the Turn 1 PreCombatMain
    //      PRIORITY prompt for the SAME seat. ForwardPrompt buffers that fresh
    //      prompt during the submit.
    //   3. The keep's AckPrompt then runs. Old (pre-#3014) code did an
    //      unconditional TryRemove -> it destroyed the fresh Turn-1 prompt.
    //   4. A client reloading right as the game starts (extremely common
    //      timing) reconnects -> JoinMatch -> ReplayPromptIfAny finds an EMPTY
    //      buffer: "no active prompt" at Turn 1 PreCombatMain, forever.
    //
    // This test drives the EXACT prod ordering for the mulligan-keep -> first
    // main same-seat handoff and asserts a reconnecting client still replays
    // the fresh Turn-1 priority prompt.
    // -----------------------------------------------------------------------
    [Fact]
    public async Task MulliganKeep_ThenFirstMainSameSeatPrompt_SurvivesForReconnect()
    {
        var repo = new EmbeddedCardRepository();
        var aliceDeck = new List<ICard>();
        for (var i = 0; i < 40; i++) aliceDeck.Add(new Land("Forest"));
        var bobDeck = new List<ICard>();
        for (var i = 0; i < 40; i++) bobDeck.Add(new Land("Island"));

        const int seed = 4242;
        using var idScope = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var facade = GameFacade.Create("Alice", "Bob", aliceDeck, bobDeck, cardRepo: repo);
        // Bob is a bot so only the HUMAN (Alice) seat is wire-driven, exactly
        // like a human-vs-bot match.
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Midrange")));

        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        const string creatorSub = "creator-sub";
        // Alice (creator/human) plays first, so her mulligan-keep is immediately
        // followed by her own Turn-1 PreCombatMain priority prompt.
        bridge.Attach(matchId, creatorSub, "bot:midrange", facade);

        await facade.StartFullGameAsync(
            firstPlayerSlot: 0, maxTurns: 2,
            rng: new GameRandom(seed), logicalClock: new LogicalClock());
        var game = facade.FullGameTask!;

        // The engine's FIRST decision owed to the human is the opening mulligan.
        // Spin briefly until ForwardPrompt has buffered it (the engine raised it
        // on the driver task during StartFullGameAsync).
        // Waited for, not polled for under a budget that a slow runner can miss (#3581).
        var mulliganPrompt = await hub.MulliganPrompt.Task.WaitAsync(HangGuard.Bound);

        mulliganPrompt.Should().NotBeNull(
            "the engine's first decision owed to the human seat is the opening " +
            "mulligan, and ForwardPrompt buffers it");

        // Mirror MatchService.ExecuteCommandOnLocalFacadeAsync EXACTLY:
        // capture the prompt being resolved BEFORE submit, await SubmitAsync
        // (which returns only once the engine has reached the next prompt),
        // then AckPrompt with the resolved prompt.
        var resolved = bridge.PeekBufferedPrompt(matchId, creatorSub);
        resolved.Should().BeSameAs(mulliganPrompt);

        await facade.SubmitAsync(new MulliganCommand(Keep: true) { PlayerId = facade.Alice.Id }); // (A)

        // After the KEEP, the engine has reached the NEXT prompt. Alice is on
        // the play, so that next prompt is HER Turn-1 PreCombatMain priority
        // decision — a fresh same-seat prompt ForwardPrompt re-buffered during
        // SubmitAsync.
        var bufferedAfterSubmit = bridge.PeekBufferedPrompt(matchId, creatorSub);
        bufferedAfterSubmit.Should().NotBeNull();
        bufferedAfterSubmit.Should().NotBeSameAs(
            mulliganPrompt,
            "the keep resolved the mulligan; the engine immediately raised a " +
            "DIFFERENT same-seat prompt (Turn-1 PreCombatMain priority)");

        bridge.AckPrompt(matchId, creatorSub, resolved); // (B)

        // The decisive assertion: after the keep's Ack, the fresh Turn-1 prompt
        // MUST still be buffered, so a reconnecting client (SignalR
        // auto-reconnect / page reload right after game start -> JoinMatch ->
        // ReplayPromptIfAny) still receives it. The pre-#3014 unconditional
        // TryRemove destroyed it here, producing the Turn-1 "no active prompt"
        // wedge (matches 74fb3159 / 18f2f499).
        bridge.PeekBufferedPrompt(matchId, creatorSub).Should().NotBeNull(
            "AckPrompt(B) for the mulligan-keep must not clobber the freshly-raised " +
            "Turn-1 PreCombatMain prompt buffered by SubmitAsync(A)");

        bridge.ReplayPromptIfAny(matchId, creatorSub, "reconnect-conn");

        hub.Connection.Should().Contain(
            c => c.ConnectionId == "reconnect-conn" && c.Event == "prompt",
            "a client reloading right after game start must still replay the " +
            "fresh Turn-1 PreCombatMain prompt — otherwise the match wedges at " +
            "Turn 1 with 'no active prompt' (field matches 74fb3159 / 18f2f499)");
    }

    // -----------------------------------------------------------------------
    // REGRESSION (turn-1, no-prior-submit variant): the VERY FIRST prompt of
    // the game (opening mulligan) — no command has been submitted/acked yet —
    // must be replayable by a client that reconnects before answering it. This
    // is the simplest possible reload-at-game-start case: the buffer was filled
    // by ForwardPrompt and nothing has cleared it, so ReplayPromptIfAny must
    // push it to the reconnecting connection.
    // -----------------------------------------------------------------------
    [Fact]
    public async Task FirstPromptOfGame_NoPriorSubmit_ReplaysOnReconnect()
    {
        var repo = new EmbeddedCardRepository();
        var aliceDeck = new List<ICard>();
        for (var i = 0; i < 40; i++) aliceDeck.Add(new Land("Forest"));
        var bobDeck = new List<ICard>();
        for (var i = 0; i < 40; i++) bobDeck.Add(new Land("Island"));

        const int seed = 4242;
        using var idScope = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var facade = GameFacade.Create("Alice", "Bob", aliceDeck, bobDeck, cardRepo: repo);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Midrange")));

        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        const string creatorSub = "creator-sub";
        bridge.Attach(matchId, creatorSub, "bot:midrange", facade);

        await facade.StartFullGameAsync(
            firstPlayerSlot: 0, maxTurns: 2,
            rng: new GameRandom(seed), logicalClock: new LogicalClock());

        // Wait for the engine's first prompt (opening mulligan) to be buffered.
        // Crucially, submit NOTHING — simulate a client that reloads the page
        // before it ever answers the opening decision.
        // Waited for, not polled for under a budget that a slow runner can miss (#3581).
        var first = await hub.FirstPrompt.Task.WaitAsync(HangGuard.Bound);

        first.Should().NotBeNull("the engine raises the opening mulligan as the first prompt");

        // Reconnect (JoinMatch -> ReplayPromptIfAny) BEFORE any submit/ack.
        bridge.ReplayPromptIfAny(matchId, creatorSub, "reconnect-conn");

        hub.Connection.Should().Contain(
            c => c.ConnectionId == "reconnect-conn" && c.Event == "prompt",
            "a client that reconnects before answering the first prompt of the " +
            "game must still replay it — no submit has cleared the buffer");
    }

    private static GameCommand RespondPassive(PromptDto prompt)
    {
        var k = prompt.ExpectedKinds;
        if (k.Contains(nameof(MulliganCommand))) return new MulliganCommand(Keep: true);
        if (k.Contains(nameof(ChooseCardsToBottomCommand)))
            return new ChooseCardsToBottomCommand(Array.Empty<Guid>());
        if (k.Contains(nameof(DeclareAttackersCommand)))
            return new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>());
        if (k.Contains(nameof(DeclareBlockersCommand)))
            return new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>());
        return new PassPriorityCommand();
    }

    [Fact]
    public void ForwardEvent_PerPlayerEnvelope_UnmappedRecipient_GetsTheSpectatorVariant_NeverPublic()
    {
        // A recipient the routing cannot map to a seat must never get the
        // full-information Public variant of a masked event (CR 706).
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var matchId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var publicView = FakeEvent("CardDrawnEvent", """{"cardName":"Bolt"}""");
        var spectatorView = FakeEvent("CardDrawnEvent", """{"hidden":true}""");
        var envelope = new EventEnvelope(publicView,
            new Dictionary<Guid, EventDto> { [aliceId] = FakeEvent(), [bobId] = FakeEvent() },
            Spectator: spectatorView);

        // Routing ids that match neither per-player key.
        bridge.ForwardEvent(matchId, envelope, DefaultRouting(Guid.NewGuid(), Guid.NewGuid()));

        hub.PerRecipient.Should().HaveCount(2);
        hub.PerRecipient.Should().OnlyContain(c => ReferenceEquals(c.Payload, spectatorView));
        hub.Group.Should().BeEmpty();
    }

    [Fact]
    public void ForwardEvent_PerPlayerEnvelope_UnmappedRecipient_WithoutASpectatorVariant_IsDropped()
    {
        var hub = new CaptureHub();
        var bridge = BuildBridge(hub);
        var aliceId = Guid.NewGuid();
        var aliceView = FakeEvent("CardDrawnEvent", """{"cardName":"Bolt"}""");
        var envelope = new EventEnvelope(FakeEvent("CardDrawnEvent", """{"cardName":"Bolt"}"""),
            new Dictionary<Guid, EventDto> { [aliceId] = aliceView });

        // creator-sub maps to Alice; opponent-sub maps to a seat with no variant.
        bridge.ForwardEvent(Guid.NewGuid(), envelope, DefaultRouting(aliceId, Guid.NewGuid()));

        hub.PerRecipient.Should().ContainSingle().Which.Payload.Should().BeSameAs(aliceView);
        hub.Group.Should().BeEmpty();
    }
}