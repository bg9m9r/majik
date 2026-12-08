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
    }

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

    public Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return SeatFor(decision.For) is { } seat
            ? AskOf(seat.Decider, seat.Kind, decision, ct)
            : Task.FromResult(TakeFallback(decision, AnswerOrigin.FallbackNoDecider, NextSequence()));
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

    private async Task<TAnswer> Judged<TAnswer>(
        IDecider decider,
        SeatKind kind,
        SeatPolicy policy,
        Decision<TAnswer> decision,
        int sequence,
        CancellationToken ct)
    {
        for (var refusals = 0; ;)
        {
            TAnswer answer;
            // The seat's time for one answer; the caller's own cancellation is not a timeout.
            using var limit = policy.Timeout is { } allowed ? TimeLimit(allowed, ct) : null;
            try
            {
                Interlocked.Increment(ref _put);
                answer = await decider.Decide(decision, limit?.Token ?? ct).ConfigureAwait(false);
            }
            catch (UnansweredDecisionException)
            {
                return TakeFallback(decision, AnswerOrigin.FallbackNotUnderstood, sequence);
            }
            catch (OperationCanceledException) when (limit is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
            {
                return TakeFallback(decision, AnswerOrigin.FallbackTimedOut, sequence);
            }

            var check = decision.Check(answer);
            if (check.IsLegal)
            {
                Decided?.Invoke(new DecisionLogEntry(sequence, decision, answer, AnswerOrigin.Decider));
                return answer;
            }

            var refused = new RefusedAnswer(sequence, decision, answer, check, kind);
            Interlocked.Increment(ref kind == SeatKind.Remote ? ref _illegalRemote : ref _illegalBot);
            Refused?.Invoke(refused);
            // TEMP-MEASURE
            if (Environment.GetEnvironmentVariable("MAJIK_REFUSED_LOG") is { Length: > 0 } tmpLog)
            {
                lock (typeof(DecisionChannel))
                    System.IO.File.AppendAllText(tmpLog, string.Join((char)9, kind, decision.GetType().Name, decision.Via, check.Problem, refused.Describe(), decision.Context.SourceName, Environment.StackTrace.Contains("Majik.Core.Api.Tests") ? "api" : "") + (char)10);
            }
            if (policy.OnIllegal == IllegalAnswerResponse.RefuseAndAskAgain)
            {
                // A protocol error of the seat: the same decision again.
                if (++refusals <= policy.MaxRefusals) continue;
            }
            else
            {
                // A defect of the seat's program. Not thrown: the game goes on
                // by the rules, and the report is what a test fails on.
                Game.EngineDiagnostics.Report(
                    Game.EngineDiagnostics.WithOrigin(new IllegalAnswerException(refused), new System.Diagnostics.StackTrace()),
                    $"{decision.For?.Name} answered a decision with something it does not allow; the fallback was taken");
            }
            return TakeFallback(decision, AnswerOrigin.FallbackIllegalAnswer, sequence);
        }
    }

    private static CancellationTokenSource TimeLimit(TimeSpan allowed, CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(allowed);
        return limit;
    }

    private TAnswer TakeFallback<TAnswer>(Decision<TAnswer> decision, AnswerOrigin origin, int sequence)
    {
        var answer = decision.Fallback;
        Interlocked.Increment(ref _fallbacks);
        Decided?.Invoke(new DecisionLogEntry(sequence, decision, answer, origin));
        return answer;
    }

    private int NextSequence() => Interlocked.Increment(ref _asked) - 1;
}

/// <summary>A player and the answer they gave.</summary>
public readonly record struct Answered<TAnswer>(Player Player, TAnswer Answer);

/// <summary>CR 101.4 — the same choice put to several players.</summary>
public static class ApnapDecisions
{
    /// <summary>
    /// CR 101.4 — when several players choose at the same time, the active
    /// player chooses first, then each other player in turn order; then what
    /// they chose happens together. Asks one decision of each player of
    /// <paramref name="turnOrder"/> still in the game, in that order, and
    /// returns the answers in the order given.
    ///
    /// <para><paramref name="decisionFor"/> builds a player's decision from the
    /// answers already given (a later player knows what an earlier one chose,
    /// CR 101.4), and returns null for a player who has nothing to choose. The
    /// decision it builds must be for that player.</para>
    ///
    /// <para>CR 101.4d (a later choice that gives an earlier player a new
    /// choice restarts the order) is the caller's until the multiplayer
    /// choices item (<c>Majik-Gaming/majik#4780</c>): ask again with what is
    /// outstanding.</para>
    /// </summary>
    public static async Task<IReadOnlyList<Answered<TAnswer>>> AskInApnapOrder<TAnswer>(
        this IDecisions decisions,
        IReadOnlyList<Player> turnOrder,
        Player active,
        Func<Player, IReadOnlyList<Answered<TAnswer>>, Decision<TAnswer>?> decisionFor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(decisionFor);

        var answers = new List<Answered<TAnswer>>();
        foreach (var player in ApnapOrdering.Players(turnOrder, active))
        {
            // CR 800.4a — a player who has left the game chooses nothing.
            if (player.HasLost) continue;
            if (decisionFor(player, answers) is not { } decision) continue;
            if (!ReferenceEquals(decision.For, player))
                throw new InvalidOperationException(
                    $"The decision built for {player.Name} is for {decision.For.Name}: each player answers their own (CR 101.4).");
            answers.Add(new Answered<TAnswer>(player, await decisions.Ask(decision, ct).ConfigureAwait(false)));
        }
        return answers;
    }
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
