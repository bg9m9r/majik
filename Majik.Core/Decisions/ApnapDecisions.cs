using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;

namespace Majik.Core.Decisions;

/// <summary>A player and the answer they gave.</summary>
public readonly record struct Answered<TAnswer>(Player Player, TAnswer Answer);

/// <summary>
/// CR 101.4 — the same choice put to several players: the one way to ask it.
/// The order is <see cref="ApnapOrdering"/>'s; no caller loops over players
/// and asks each (<c>ApnapOrderGuardTests</c>).
/// </summary>
public static class ApnapDecisions
{
    /// <summary>
    /// CR 101.4 — when several players choose at the same time, the active
    /// player chooses first, then each other player in turn order; then what
    /// they chose happens together. Asks one decision of each player of
    /// <paramref name="turnOrder"/> still in the game (CR 800.4a), in that
    /// order, and returns the answers in the order they were given. The caller
    /// then carries all of them out together.
    ///
    /// <para><paramref name="decisionFor"/> builds a player's decision from the
    /// answers already given: a later player knows what an earlier one chose
    /// (CR 101.4b; a caller whose choice is of hidden cards leaves them out of
    /// what it shows, CR 101.4a). It returns null for a player who has nothing
    /// to choose, and the decision it builds must be for that player. It only
    /// reads: it is asked again for a player who had nothing to choose each
    /// time another player has answered.</para>
    ///
    /// <para>CR 101.4d — when a choice gives a player earlier in the order a
    /// choice to make that they did not have, the order starts again for every
    /// choice still to make: after each answer the next player asked is the
    /// first in APNAP order who has not answered and now has something to
    /// choose. Each player answers once.</para>
    /// </summary>
    /// <param name="active">The active player; null before the first turn (the turn order as it stands).</param>
    public static async Task<IReadOnlyList<Answered<TAnswer>>> AskInApnapOrder<TAnswer>(
        this IDecisions decisions,
        IReadOnlyList<Player> turnOrder,
        Player? active,
        Func<Player, IReadOnlyList<Answered<TAnswer>>, Decision<TAnswer>?> decisionFor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(decisionFor);

        var order = ApnapOrdering.Players(turnOrder, active);
        var answers = new List<Answered<TAnswer>>();
        while (true)
        {
            Player? next = null;
            Decision<TAnswer>? decision = null;
            for (var i = 0; i < order.Count && next is null; i++)
            {
                var player = order[i];
                // CR 800.4a — a player who has left the game chooses nothing.
                if (player is null || player.HasLost || HasAnswered(answers, player)) continue;
                decision = decisionFor(player, answers);
                if (decision is not null) next = player;
            }

            if (next is null || decision is null) return answers;
            if (!ReferenceEquals(decision.For, next))
                throw new InvalidOperationException(
                    $"The decision built for {next.Name} is for {decision.For.Name}: each player answers their own (CR 101.4).");
            answers.Add(new Answered<TAnswer>(next, await decisions.Ask(decision, ct).ConfigureAwait(false)));
        }
    }

    /// <summary>
    /// <see cref="AskInApnapOrder{TAnswer}(IDecisions, IReadOnlyList{Player}, Player?, Func{Player, IReadOnlyList{Answered{TAnswer}}, Decision{TAnswer}?}, CancellationToken)"/>
    /// for some players of <paramref name="game"/>: an "each opponent", "each
    /// player who …". <paramref name="players"/> says who is asked, in any
    /// order; they are asked in APNAP order.
    /// </summary>
    public static Task<IReadOnlyList<Answered<TAnswer>>> AskInApnapOrder<TAnswer>(
        this IDecisions decisions,
        GameContext game,
        IEnumerable<Player> players,
        Func<Player, IReadOnlyList<Answered<TAnswer>>, Decision<TAnswer>?> decisionFor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(decisionFor);

        var asked = players as IReadOnlyCollection<Player> ?? players.ToList();
        return decisions.AskInApnapOrder<TAnswer>(
            game.AllPlayers,
            game.ActivePlayer,
            (player, earlier) => IsOneOf(asked, player) ? decisionFor(player, earlier) : null,
            ct);
    }

    /// <summary>
    /// "An opponent" that is not a target (CR 102.2, 115.10): the decision
    /// that puts <paramref name="candidates"/> to <paramref name="chooser"/>.
    /// It carries the opponents to choose from, so it reads the same at two
    /// seats and at five.
    /// </summary>
    public static ChooseOne<Player> AnOpponent(
        Player chooser,
        IReadOnlyList<Player> candidates,
        string prompt,
        GameContext? view = null,
        BotIntent intent = BotIntent.None,
        ICard? source = null)
    {
        ArgumentNullException.ThrowIfNull(chooser);
        ArgumentNullException.ThrowIfNull(candidates);
        return new ChooseOne<Player>(
            chooser,
            new DecisionContext(DecisionReason.Player, prompt) { View = view, Intent = intent, Source = source },
            candidates);
    }

    /// <summary>
    /// Asks <paramref name="chooser"/> to choose an opponent
    /// (<see cref="AnOpponent"/>) wherever there is more than one to choose
    /// from. With one candidate there is nothing to choose and nobody is
    /// asked; with none the answer is null.
    /// </summary>
    public static async Task<Player?> ChooseOpponent(
        this IDecisions decisions,
        Player chooser,
        IReadOnlyList<Player> candidates,
        string prompt,
        GameContext? view = null,
        BotIntent intent = BotIntent.None,
        ICard? source = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0];
        return await decisions.Ask(AnOpponent(chooser, candidates, prompt, view, intent, source), ct)
            .ConfigureAwait(false);
    }

    private static bool HasAnswered<TAnswer>(List<Answered<TAnswer>> answers, Player player)
    {
        for (var i = 0; i < answers.Count; i++)
        {
            if (ReferenceEquals(answers[i].Player, player)) return true;
        }
        return false;
    }

    private static bool IsOneOf(IReadOnlyCollection<Player> players, Player player)
    {
        foreach (var one in players)
        {
            if (ReferenceEquals(one, player)) return true;
        }
        return false;
    }
}

/// <summary>
/// Decisions answered by the agents a caller names, for code that asks with no
/// game to ask through (an effect resolved by hand) or that is given an agent
/// for a player (a test seat): each decision goes to the agent
/// <paramref name="agentFor"/> gives for its player, through the same adapter
/// a game's channel uses. A player it gives no agent for is asked through
/// <paramref name="otherwise"/>, or, with none, takes the decision's
/// <see cref="Decision{TAnswer}.Fallback"/>. Gone with <c>IPlayerAgent</c>
/// (step 8.6), when every question has a game's channel.
/// </summary>
internal sealed class AgentDecisions(Func<Player, IPlayerAgent?> agentFor, IDecisions? otherwise = null) : IDecisions
{
    /// <summary>One agent answers for every player asked: a choice made for
    /// one player, by the agent the caller holds for them.</summary>
    public static AgentDecisions Of(IPlayerAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return new AgentDecisions(new One(agent).For);
    }

    private sealed class One(IPlayerAgent agent)
    {
        public IPlayerAgent? For(Player player) => agent;
    }

    public Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (agentFor(decision.For) is not { } agent)
            return otherwise is null ? Task.FromResult(decision.Fallback) : otherwise.Ask(decision, ct);
        // Judged as every answer is (#4610): by the channel of the player's
        // game, or by one of no game.
        var channel = decision.For.Game?.Services.Decisions ?? DecisionChannel.OfNoGame();
        return channel.AskOf(channel.DeciderOf(agent), agent.Kind, decision, ct);
    }

    public bool IsSeated(Player player) => agentFor(player) is not null || (otherwise?.IsSeated(player) ?? false);

    /// <summary><see cref="OfferedOnly.PicksOnlyFromOffered"/> for the agents named here.</summary>
    internal bool PicksOnlyFromOffered(Player player) =>
        agentFor(player) is { } agent
            ? agent.WantsSynthesizedTargetCandidates
            : otherwise?.PicksOnlyFromOffered(player) ?? false;
}

/// <summary>
/// Whether whoever answers for a player can pick only from what a prompt
/// offers, so that a prompt with nothing to pick must not be put to them
/// (#3495). Gone with <c>IPlayerAgent</c> (step 8.6).
/// </summary>
internal static class OfferedOnly
{
    public static bool PicksOnlyFromOffered(this IDecisions decisions, Player player) => decisions switch
    {
        DecisionChannel channel => channel.AnswersOnlyFromOffered(player),
        AgentDecisions agents => agents.PicksOnlyFromOffered(player),
        _ => false,
    };
}
