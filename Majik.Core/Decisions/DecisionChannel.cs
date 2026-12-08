using System.Runtime.CompilerServices;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;

namespace Majik.Core.Decisions;

/// <summary>
/// A game's decisions channel (<see cref="Game.GameServices.Decisions"/>):
/// the one <see cref="IDecisions"/> of the game. It finds who answers for the
/// asked player, hands them the decision and publishes the decision with its
/// answer (<see cref="Decided"/>).
///
/// <para><b>Who answers.</b> A player's <see cref="IDecider"/> is the one
/// seated here (<see cref="Seat"/>), or else the <see cref="IPlayerAgent"/>
/// registered for the player in this game's <see cref="AgentRegistry"/> store,
/// through <see cref="AgentDecider"/>: every agent a game has is a decider of
/// its channel with nothing further to register. While a player is controlled
/// by another (<see cref="ControlPlayerRegistry"/>), the controller's decider
/// answers; that is decided here and nowhere else.</para>
///
/// <para><b>No answer.</b> Nothing here answers for a player. When nobody is
/// seated for the asked player, or their decider has no answer for the kind
/// of decision, the decision's own <see cref="Decision{TAnswer}.Fallback"/>
/// is taken, published with its <see cref="AnswerOrigin"/> and counted
/// (<see cref="FallbacksTaken"/>), so a soak can hold the count at zero.</para>
///
/// <para>Whether an answer is legal is the decision's
/// <see cref="Decision{TAnswer}.Check"/>. The channel does not refuse an
/// answer yet: until step 8.2 the code that asked still judges it, as it did.</para>
/// </summary>
public sealed class DecisionChannel : IDecisions
{
    private readonly AgentRegistry.Store _agents;
    private readonly ControlPlayerRegistry _control;
    private readonly Dictionary<Guid, IDecider> _deciders = new();
    private readonly ConditionalWeakTable<IPlayerAgent, AgentDecider> _adapters = new();
    private readonly Dictionary<Guid, ChannelAgent> _through = new();
    private int _asked;
    private int _fallbacks;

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

    /// <summary>How many decisions have been asked in this game.</summary>
    public int Asked => Volatile.Read(ref _asked);

    /// <summary>How many of them took the decision's fallback instead of a decider's answer.</summary>
    public int FallbacksTaken => Volatile.Read(ref _fallbacks);

    /// <summary>Seat <paramref name="decider"/> to answer <paramref name="player"/>'s decisions.</summary>
    public void Seat(Player player, IDecider decider)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(decider);
        lock (_deciders) _deciders[player.Id] = decider;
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
    public IDecider? DeciderFor(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var who = _control.EffectiveDecisionMaker(player);
        lock (_deciders)
        {
            if (_deciders.TryGetValue(who.Id, out var seated)) return seated;
        }
        IPlayerAgent? agent;
        lock (_agents.Lock) _agents.Agents.TryGetValue(who.Id, out agent);
        return agent is null ? null : DeciderOf(agent);
    }

    public Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return DeciderFor(decision.For) is { } decider
            ? AskOf(decider, decision, ct)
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

    /// <summary>The decider that answers with <paramref name="agent"/>: one per agent.</summary>
    internal IDecider DeciderOf(IPlayerAgent agent) =>
        // An agent that already asks through this channel is answered by the
        // agent behind it: asking it again would pass the channel twice.
        agent is ChannelAgent through && ReferenceEquals(through.Channel, this)
            ? DeciderOf(through.Agent)
            : _adapters.GetValue(agent, static a => new AgentDecider(a));

    /// <summary>Put <paramref name="decision"/> to <paramref name="decider"/>, whoever is seated.</summary>
    internal Task<TAnswer> AskOf<TAnswer>(IDecider decider, Decision<TAnswer> decision, CancellationToken ct)
    {
        var sequence = NextSequence();
        Task<TAnswer> pending;
        try
        {
            pending = decider.Decide(decision, ct);
        }
        catch (UnansweredDecisionException)
        {
            return Task.FromResult(TakeFallback(decision, AnswerOrigin.FallbackNotUnderstood, sequence));
        }
        // Answered at once and nobody listening: the answer goes back as it is.
        return Decided is null && pending.IsCompletedSuccessfully ? pending : Answered(pending, decision, sequence);
    }

    private async Task<TAnswer> Answered<TAnswer>(Task<TAnswer> pending, Decision<TAnswer> decision, int sequence)
    {
        TAnswer answer;
        try
        {
            answer = await pending.ConfigureAwait(false);
        }
        catch (UnansweredDecisionException)
        {
            return TakeFallback(decision, AnswerOrigin.FallbackNotUnderstood, sequence);
        }
        Decided?.Invoke(new DecisionLogEntry(sequence, decision, answer, AnswerOrigin.Decider));
        return answer;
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
