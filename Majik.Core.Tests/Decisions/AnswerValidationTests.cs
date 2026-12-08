using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// #4610 — every answer is judged in one place, the game's decisions channel,
/// however the agent was come by, and one policy says what a missing or illegal
/// answer leads to. The illegal answer used here is a negative X (CR 107.3),
/// whose fallback is 0.
/// </summary>
public sealed class AnswerValidationTests : IDisposable
{
    private readonly TestGame _game = new();
    private readonly Card _source;
    private readonly List<RefusedAnswer> _refused = new();
    private readonly List<DecisionLogEntry> _decided = new();

    public AnswerValidationTests()
    {
        _source = _game.Place(_game.Alice, "Walking Ballista", ZoneType.Hand);
        Channel.Refused += _refused.Add;
        Channel.Decided += _decided.Add;
    }

    public void Dispose() => _game.Dispose();

    private DecisionChannel Channel => _game.Services.Decisions;

    private Player Alice => _game.Alice;

    private ChooseNumber X() => new(Alice, new DecisionContext(DecisionReason.X) { Source = _source });

    /// <summary>Answers each decision with the next of <paramref name="answers"/>, the last one for good.</summary>
    private sealed class Answers(params int[] answers) : IDecider
    {
        private int _next;

        public int Asked => _next;

        public Task<TAnswer> Decide<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default) =>
            Task.FromResult((TAnswer)(object)answers[Math.Min(_next++, answers.Length - 1)]);
    }

    /// <summary>Never answers; ends when its time is cancelled.</summary>
    private sealed class Waiting : IDecider
    {
        public async Task<TAnswer> Decide<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return default!;
        }
    }

    // ── The policy ──────────────────────────────────────────────────────

    [Fact]
    public async Task ABotsIllegalAnswer_IsReportedAsAFault_AndTheFallbackIsTaken()
    {
        var bot = new Answers(-1);
        Channel.Seat(Alice, bot, SeatKind.Bot);
        var decision = X();
        var reported = new List<IllegalAnswerException>();
        void OnFault(Exception ex, string context)
        {
            // The event is the process's: only this test's decision counts.
            if (ex is IllegalAnswerException illegal && ReferenceEquals(illegal.Refused.Decision, decision))
                reported.Add(illegal);
        }

        EngineDiagnostics.Reported += OnFault;
        try
        {
            (await Channel.Ask(decision)).Should().Be(0);
        }
        finally
        {
            EngineDiagnostics.Reported -= OnFault;
        }

        bot.Asked.Should().Be(1, "a program is not asked again");
        reported.Should().ContainSingle().Which.Refused.Answer.Should().Be(-1);
        _refused.Should().ContainSingle().Which.Seat.Should().Be(SeatKind.Bot);
        _decided.Should().ContainSingle().Which.Origin.Should().Be(AnswerOrigin.FallbackIllegalAnswer);
        Channel.IllegalAnswers(SeatKind.Bot).Should().Be(1);
        Channel.FallbacksTaken.Should().Be(1);
    }

    [Fact]
    public async Task ARemoteSeatsIllegalAnswer_IsRefused_AndTheSameDecisionIsAskedAgain()
    {
        var seat = new Answers(-1, 3);
        Channel.Seat(Alice, seat, SeatKind.Remote);

        (await Channel.Ask(X())).Should().Be(3);

        seat.Asked.Should().Be(2);
        Channel.PutToDeciders.Should().Be(2);
        Channel.Asked.Should().Be(1);
        _refused.Should().ContainSingle().Which.Seat.Should().Be(SeatKind.Remote);
        _decided.Should().ContainSingle().Which.Origin.Should().Be(AnswerOrigin.Decider);
        Channel.IllegalAnswers(SeatKind.Remote).Should().Be(1);
        Channel.IllegalAnswers(SeatKind.Bot).Should().Be(0);
        Channel.FallbacksTaken.Should().Be(0);
    }

    [Fact]
    public async Task ARemoteSeatThatOnlyAnswersIllegally_IsGivenUpOn_AfterTheRefusalsItsPolicyAllows()
    {
        var seat = new Answers(-1);
        Channel.Seat(Alice, seat, SeatKind.Remote);

        (await Channel.Ask(X())).Should().Be(0);

        var allowed = DecisionPolicy.Default.Remote.MaxRefusals;
        seat.Asked.Should().Be(allowed + 1);
        Channel.IllegalAnswers(SeatKind.Remote).Should().Be(allowed + 1);
        _decided.Should().ContainSingle().Which.Origin.Should().Be(AnswerOrigin.FallbackIllegalAnswer);
    }

    [Fact]
    public async Task ASeatOutOfTime_HasTheFallbackTaken_AndItIsRecorded()
    {
        Channel.Policy = DecisionPolicy.Default with
        {
            Remote = DecisionPolicy.Default.Remote with { Timeout = TimeSpan.FromMilliseconds(20) },
        };
        Channel.Seat(Alice, new Waiting(), SeatKind.Remote);

        (await Channel.Ask(X())).Should().Be(0);

        _decided.Should().ContainSingle().Which.Origin.Should().Be(AnswerOrigin.FallbackTimedOut);
        Channel.FallbacksTaken.Should().Be(1);
        _refused.Should().BeEmpty();
    }

    [Fact]
    public async Task TheAskingCodeCancelling_IsNoTimeout()
    {
        Channel.Policy = DecisionPolicy.Default with
        {
            Remote = DecisionPolicy.Default.Remote with { Timeout = TimeSpan.FromMinutes(5) },
        };
        Channel.Seat(Alice, new Waiting(), SeatKind.Remote);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        var ask = () => Channel.Ask(X(), cancel.Token);

        await ask.Should().ThrowAsync<OperationCanceledException>();
        _decided.Should().BeEmpty();
        Channel.FallbacksTaken.Should().Be(0);
    }

    // ── Every way to an agent ───────────────────────────────────────────

    private async Task IsJudged(Func<IPlayerAgent> agent)
    {
        _game.Script(Alice).QueueX(-1);

        var answer = await agent().ChooseXAsync(_game.Context(Alice), _source);

        answer.Should().Be(0, "the channel refuses a negative X and takes the fallback");
        _refused.Should().ContainSingle().Which.Answer.Should().Be(-1);
    }

    [Fact]
    public Task TheAgentTheRegistryGives_IsAskedThroughTheChannel() =>
        IsJudged(() => AgentRegistry.Get(Alice)!);

    [Fact]
    public Task TheAgentAResolutionGivesForAnotherPlayer_IsAskedThroughTheChannel() =>
        IsJudged(() => new ResolutionContext(_game.Bob, null, null, []).AgentFor(Alice)!);

    [Fact]
    public Task TheAgentADriverAsks_IsAskedThroughTheChannel() =>
        IsJudged(() => _game.Game.Drive(new Dictionary<Player, IPlayerAgent>
        {
            [Alice] = _game.Script(Alice),
            [_game.Bob] = _game.Script(_game.Bob),
        }).AgentFor(Alice));

    [Fact]
    public async Task AnAgentACallerNames_IsJudgedLikeAnyOther()
    {
        _game.Script(Alice).QueueX(-1);

        var answer = await AgentDecisions.Of(_game.Script(Alice)).Ask(X() with
        {
            Context = new DecisionContext(DecisionReason.X) { Source = _source, View = _game.Context(Alice) },
        });

        answer.Should().Be(0);
        _refused.Should().ContainSingle();
    }

    [Fact]
    public void TheRegistry_KeepsTheSeatsOwnAgent_AlsoWhenGivenOneAskedThroughTheChannel()
    {
        AgentRegistry.Set(Alice, AgentRegistry.Get(Alice)!);

        AgentRegistry.Registered(Alice).Should().BeSameAs(_game.Script(Alice));
    }

    // ── No default answers ──────────────────────────────────────────────

    [Fact]
    public void NoMemberOfTheAgentOrDeciderInterfaces_HasADefaultImplementation()
    {
        foreach (var type in new[] { typeof(IPlayerAgent), typeof(IDecider), typeof(IDecisions) })
        {
            type.GetMethods().Where(m => !m.IsAbstract && !m.IsStatic).Select(m => m.Name)
                .Should().BeEmpty($"a default on {type.Name} answers for a seat that never said so");
        }
    }
}
