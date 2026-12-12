using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;

namespace Majik.Core.Decisions;

/// <summary>
/// A game's decisions channel (<see cref="Game.GameServices.Decisions"/>):
/// the one <see cref="IDecisions"/> of the game. It finds who answers for the
/// asked player, hands them the decision, judges the answer and publishes the
/// decision with its answer (<see cref="Decided"/>).
///
/// <para><b>Who answers.</b> A player's <see cref="IDecider"/> is the one
/// seated here (<see cref="Seat"/>), or else the <see cref="IPlayerAgent"/>
/// registered for the player in this game's <see cref="AgentRegistry"/> store,
/// through <see cref="AgentDecider"/>: every agent a game has is a decider of
/// its channel with nothing further to register. While a player is controlled
/// by another (<see cref="ControlPlayerRegistry"/>), the controller's decider
/// answers; that is decided here and nowhere else.</para>
///
/// <para><b>The one validation point.</b> Every answer, whoever gave it, is
/// judged here by the decision's own <see cref="Decision{TAnswer}.Check"/>
/// before the code that asked sees it, so that code is never handed an answer
/// its decision does not allow and has nothing to check. What an illegal
/// answer leads to is the <see cref="Policy"/> of the seat's kind: a bot's is
/// a defect, reported as a contained engine fault and replaced by the
/// fallback; a remote seat's is a protocol error, refused
/// (<see cref="Refused"/>) and asked again.</para>
///
/// <para><b>No answer.</b> Nothing here answers for a player. When nobody is
/// seated for the asked player, their decider has no answer for the kind of
/// decision, or it gives none in the time its seat is allowed, the decision's
/// own <see cref="Decision{TAnswer}.Fallback"/> is taken, published with its
/// <see cref="AnswerOrigin"/> and counted (<see cref="FallbacksTaken"/>), so a
/// soak can hold the count at zero.</para>
/// </summary>
public sealed class DecisionChannel : IDecisions
{
    private readonly AgentRegistry.Store _agents;
    private readonly ControlPlayerRegistry _control;
    private readonly Dictionary<Guid, (IDecider Decider, SeatKind Kind)> _deciders = new();
    private readonly Dictionary<Guid, ChannelAgent> _through = new();
    private int _asked;
    private int _put;
    private int _fallbacks;
    private int _illegalBot;
    private int _illegalRemote;

    internal DecisionChannel(AgentRegistry.Store agents, ControlPlayerRegistry control)
    {
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _control = control ?? throw new ArgumentNullException(nameof(control));
        // What the registry hands out for a player of this game asks through here.
        _agents.Channel = this;
    }

    /// <summary>A channel of no game, for a question put by code run by hand
    /// (<see cref="AgentDecisions"/>): the answer is judged like any other.</summary>
    internal static DecisionChannel OfNoGame() => new(new AgentRegistry.Store(), new ControlPlayerRegistry());

    /// <summary>
    /// Every decision of the game with its answer, as it is answered, on the
    /// flow that asked. What a replay log is written from
    /// (<see cref="DecisionLog"/>). A handler must not throw.
    /// </summary>
    public event Action<DecisionLogEntry>? Decided;

    /// <summary>Every answer the channel refused, as it is refused, on the
    /// flow that asked. A handler must not throw.</summary>
    public event Action<RefusedAnswer>? Refused;

    /// <summary>What a missing or illegal answer leads to, by kind of seat.</summary>
    public DecisionPolicy Policy { get; set; } = DecisionPolicy.Default;

    /// <summary>How many decisions have been asked in this game.</summary>
    public int Asked => Volatile.Read(ref _asked);

    /// <summary>How many times a decision was put to a decider: once for each
    /// decision that has one, and once more for each time it was asked again.</summary>
    public int PutToDeciders => Volatile.Read(ref _put);

    /// <summary>How many of them took the decision's fallback instead of a decider's answer.</summary>
    public int FallbacksTaken => Volatile.Read(ref _fallbacks);

    /// <summary>How many answers of seats of <paramref name="kind"/> were refused as not allowed.</summary>
    public int IllegalAnswers(SeatKind kind) =>
        Volatile.Read(ref kind == SeatKind.Remote ? ref _illegalRemote : ref _illegalBot);

    /// <summary>Seat <paramref name="decider"/> to answer <paramref name="player"/>'s decisions.</summary>
    public void Seat(Player player, IDecider decider, SeatKind kind = SeatKind.Bot)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(decider);
        lock (_deciders) _deciders[player.Id] = (decider, kind);
    }

    /// <summary>Remove the decider seated for <paramref name="player"/> by <see cref="Seat"/>.</summary>
    public void Unseat(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        lock (_deciders) _deciders.Remove(player.Id);
    }

    public bool IsSeated(Player player) => DeciderFor(player) is not null;

    /// <summary><see cref="OfferedOnly.PicksOnlyFromOffered"/> for this game's seats.</summary>
    internal bool AnswersOnlyFromOffered(Player player) =>
        SeatFor(player) is { } seat
        && (seat.Decider is AgentDecider adapter
            ? adapter.Agent.WantsSynthesizedTargetCandidates
            : seat.Kind == SeatKind.Remote);

    /// <summary>
    /// Who answers <paramref name="player"/>'s decisions now: the decider of
    /// the player who controls them, if another does, else their own. Null
    /// when nobody is seated for that player.
    /// </summary>
    public IDecider? DeciderFor(Player player) => SeatFor(player)?.Decider;

    /// <summary>The kind of seat that answers <paramref name="player"/>'s
    /// decisions now; null when nobody is seated for that player.</summary>
    public SeatKind? KindOf(Player player) => SeatFor(player)?.Kind;

    private (IDecider Decider, SeatKind Kind)? SeatFor(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var who = _control.EffectiveDecisionMaker(player);
        lock (_deciders)
        {
            if (_deciders.TryGetValue(who.Id, out var seated)) return seated;
        }
        return RegisteredAgent(who) is { } agent ? (DeciderOf(agent), agent.Kind) : null;
    }

    /// <summary>The agent registered for <paramref name="player"/> in this
    /// game's store, as it was registered.</summary>
    private IPlayerAgent? RegisteredAgent(Player player)
    {
        lock (_agents.Lock) return _agents.Agents.TryGetValue(player.Id, out var agent) ? agent : null;
    }

    /// <summary>The agent that makes <paramref name="player"/>'s choices now,
    /// asking through this channel: the controller's while another player
    /// controls them (CR 720.1), else their own. Null when none is registered
    /// (<see cref="PlayerDecisions.AgentOf"/>).</summary>
    internal IPlayerAgent? AgentOf(Player player) =>
        RegisteredAgent(_control.EffectiveDecisionMaker(player)) is { } agent ? Through(player, agent) : null;

    public Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return SeatFor(decision.For) is { } seat
            ? AskOf(seat.Decider, seat.Kind, decision, ct)
            : Task.FromResult(TakeFallback(decision, kind: null, AnswerOrigin.FallbackNoDecider, NextSequence()));
    }

    /// <summary>
    /// <paramref name="agent"/> as an <see cref="IPlayerAgent"/> whose every
    /// prompt is asked through this channel, of <paramref name="agent"/>
    /// itself: what a driver of this game is given in place of the agent, so
    /// the prompt calls that exist today pass through the channel unchanged.
    /// </summary>
    public IPlayerAgent Through(Player seat, IPlayerAgent agent)
    {
        ArgumentNullException.ThrowIfNull(seat);
        ArgumentNullException.ThrowIfNull(agent);
        if (agent is ChannelAgent already && ReferenceEquals(already.Channel, this)) return agent;
        lock (_through)
        {
            // One per seat for as long as the seat keeps its agent.
            if (_through.TryGetValue(seat.Id, out var through) && ReferenceEquals(through.Agent, agent)
                && ReferenceEquals(through.Seat, seat))
            {
                return through;
            }
            return _through[seat.Id] = new ChannelAgent(this, seat, agent);
        }
    }

    /// <summary>
    /// <paramref name="agents"/> as a map that gives, for each seat, its agent
    /// asked through this channel (<see cref="Through(Player, IPlayerAgent)"/>).
    /// A view: an agent replaced in <paramref name="agents"/> afterwards is the
    /// one asked from then on.
    /// </summary>
    public IReadOnlyDictionary<Player, IPlayerAgent> Through(IReadOnlyDictionary<Player, IPlayerAgent> agents) =>
        new ChannelAgents(this, agents ?? throw new ArgumentNullException(nameof(agents)));

    /// <summary>The decider that answers with <paramref name="agent"/>. The
    /// adapter holds nothing but the agent, so none is kept.</summary>
    internal IDecider DeciderOf(IPlayerAgent agent) =>
        // An agent that already asks through this channel is answered by the
        // agent behind it: asking it again would pass the channel twice.
        agent is ChannelAgent through && ReferenceEquals(through.Channel, this)
            ? DeciderOf(through.Agent)
            : new AgentDecider(agent);

    /// <summary>
    /// Put <paramref name="decision"/> to <paramref name="decider"/>, a seat
    /// of <paramref name="kind"/>, and judge its answer: the one place an
    /// answer of this game is judged.
    /// </summary>
    internal Task<TAnswer> AskOf<TAnswer>(
        IDecider decider, SeatKind kind, Decision<TAnswer> decision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decider);
        ArgumentNullException.ThrowIfNull(decision);
        return Judged(decider, kind, Policy.For(kind), decision, NextSequence(), ct);
    }

    /// <summary>Review a declaration after its payment was reversed, using
    /// the agent already routed to the effective chooser (CR 722.1).</summary>
    internal Task<TAnswer> ReviewOf<TAnswer>(
        IPlayerAgent agent, Decision<TAnswer> decision, string reason, CancellationToken ct) =>
        AwaitCorrection(DeciderOf(agent), agent.Kind, Policy.For(agent.Kind), decision, NextSequence(),
            reason, decision.Fallback, attempt: 1, ct);

    private async Task<TAnswer> Judged<TAnswer>(
        IDecider decider,
        SeatKind kind,
        SeatPolicy policy,
        Decision<TAnswer> decision,
        int sequence,
        CancellationToken ct)
    {
        if (policy.RequiresCorrection && decision.CorrectionReason is { } reason)
            return await AwaitCorrection(decider, kind, policy, decision, sequence, reason, decision.Fallback, 1, ct)
                .ConfigureAwait(false);

        for (var refusals = 0; ;)
        {
            TAnswer answer;
            // The seat's time for one answer; the caller's own cancellation is not a timeout.
            using var limit = policy.Timeout is { } allowed ? TimeLimit(allowed, ct) : null;
            try
            {
                Interlocked.Increment(ref _put);
                decision.For.Game?.BeginDecisionAttempt(refusals + 1, Game.DeparturePhase.Attempt);
                answer = decision.Read(await decider.Decide(decision, limit?.Token ?? ct).ConfigureAwait(false));
            }
            catch (UnansweredDecisionException)
            {
                return TakeFallback(decision, kind, AnswerOrigin.FallbackNotUnderstood, sequence);
            }
            catch (OperationCanceledException) when (limit is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
            {
                return TakeFallback(decision, kind, AnswerOrigin.FallbackTimedOut, sequence);
            }

            var check = decision.Check(answer);
            if (check.IsLegal)
            {
                Decided?.Invoke(new DecisionLogEntry(sequence, decision, answer, AnswerOrigin.Decider));
                return decision.Accepted(answer);
            }

            var refused = new RefusedAnswer(sequence, decision, answer, check, kind);
            Interlocked.Increment(ref kind == SeatKind.Remote ? ref _illegalRemote : ref _illegalBot);
            Refused?.Invoke(refused);
            if (policy.RequiresCorrection)
            {
                // A protocol error of the seat: the same decision again, and
                // the next prompt says what was wrong with the last answer.
                if (++refusals <= policy.MaxRefusals)
                {
                    (decider as ICorrectionDecider)?.NotifyRefusal(refused);
                    continue;
                }
                return await AwaitCorrection(decider, kind, policy, decision, sequence, check.Problem!,
                    decision.Corrected(answer), refusals + 1, ct).ConfigureAwait(false);
            }
            if (refusals++ < decision.AsksAgain) continue;
            // A defect of the seat's program. The diagnostic lets hosts and tests report it.
            Game.EngineDiagnostics.Report(
                Game.EngineDiagnostics.WithOrigin(new IllegalAnswerException(refused), new System.Diagnostics.StackTrace()),
                (decision.Context.SourceName is { } source ? $"{source}: " : "")
                    + $"{decision.For?.Name} answered a decision with something it does not allow; the fallback was taken");
            RequireEntryAnswer(decision, kind, AnswerOrigin.FallbackIllegalAnswer);
            return Take(decision, decision.Corrected(answer), AnswerOrigin.FallbackIllegalAnswer, sequence);
        }
    }

    private async Task<TAnswer> AwaitCorrection<TAnswer>(
        IDecider decider, SeatKind kind, SeatPolicy policy, Decision<TAnswer> decision, int sequence,
        string reason, TAnswer suggestion, int attempt, CancellationToken ct)
    {
        if (decider is not ICorrectionDecider interactive) throw new UnsupportedCorrectionException(decision);

        ct.ThrowIfCancellationRequested();
        DecisionProposal<TAnswer>? proposal = decision.Check(suggestion).IsLegal ? new(suggestion) : null;
        var correction = new DecisionCorrection<TAnswer>(sequence, decision, reason, proposal);
        using var limit = policy.Timeout is { } allowed ? TimeLimit(allowed, ct) : null;
        TAnswer answer;
        try
        {
            Interlocked.Increment(ref _put);
            decision.For.Game?.BeginDecisionAttempt(attempt, Game.DeparturePhase.Correction);
            answer = decision.Read(await interactive.Correct(correction, limit?.Token ?? ct).ConfigureAwait(false));
        }
        catch (CorrectionSeatClosedException)
        {
            ct.ThrowIfCancellationRequested();
            if (proposal is not { } legal || !decision.Check(legal.Answer).IsLegal) throw;
            return Take(decision, legal.Answer, AnswerOrigin.FallbackSeatClosed, sequence);
        }
        catch (OperationCanceledException) when (limit is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
        {
            return TakeFallback(decision, kind, AnswerOrigin.FallbackTimedOut, sequence);
        }

        ct.ThrowIfCancellationRequested();
        if (decision.Check(answer) is { IsLegal: false } rejected)
            throw new InvalidOperationException($"The correction completed with an illegal answer: {rejected.Problem}");
        Decided?.Invoke(new DecisionLogEntry(sequence, decision, answer, AnswerOrigin.Decider));
        return decision.Accepted(answer);
    }

    private static CancellationTokenSource TimeLimit(TimeSpan allowed, CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(allowed);
        return limit;
    }

    private TAnswer TakeFallback<TAnswer>(Decision<TAnswer> decision, SeatKind? kind, AnswerOrigin origin, int sequence)
    {
        RequireEntryAnswer(decision, kind, origin);
        return Take(decision, decision.Fallback, origin, sequence);
    }

    // A program or a missing seat that leaves an entry question unanswered is a defect. A
    // person's client that never gives a legal answer is not: the game goes on with the
    // decision's own legal default.
    private static void RequireEntryAnswer(Decision decision, SeatKind? kind, AnswerOrigin origin)
    {
        if (decision.Context.Entering is not null && kind != SeatKind.Remote)
            throw new UnansweredEntryDecisionException(decision.For, origin);
    }

    private TAnswer Take<TAnswer>(Decision<TAnswer> decision, TAnswer answer, AnswerOrigin origin, int sequence)
    {
        Interlocked.Increment(ref _fallbacks);
        Decided?.Invoke(new DecisionLogEntry(sequence, decision, answer, origin));
        return decision.Accepted(answer);
    }

    private int NextSequence() => Interlocked.Increment(ref _asked) - 1;
}

/// <summary>
/// A seat-to-agent map seen through a game's <see cref="DecisionChannel"/>:
/// each lookup gives the seat's agent as one that asks through the channel.
/// A view of the map it is given, like <see cref="ControlAwareAgentMap"/>.
/// </summary>
internal sealed class ChannelAgents(DecisionChannel channel, IReadOnlyDictionary<Player, IPlayerAgent> agents)
    : IReadOnlyDictionary<Player, IPlayerAgent>
{
    public IPlayerAgent this[Player key] => channel.Through(key, agents[key]);

    public IEnumerable<Player> Keys => agents.Keys;

    public IEnumerable<IPlayerAgent> Values => agents.Select(seat => channel.Through(seat.Key, seat.Value));

    public int Count => agents.Count;

    public bool ContainsKey(Player key) => agents.ContainsKey(key);

    public bool TryGetValue(Player key, out IPlayerAgent value)
    {
        if (agents.TryGetValue(key, out var agent) && agent is not null)
        {
            value = channel.Through(key, agent);
            return true;
        }
        value = null!;
        return false;
    }

    public IEnumerator<KeyValuePair<Player, IPlayerAgent>> GetEnumerator()
    {
        foreach (var (seat, agent) in agents)
            yield return new KeyValuePair<Player, IPlayerAgent>(seat, channel.Through(seat, agent));
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class UnansweredEntryDecisionException(Player player, AnswerOrigin origin)
    : InvalidOperationException($"Entry choice for {player.Name} was unanswered ({origin}).");
