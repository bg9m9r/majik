using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;

namespace Majik.Core.Players.Agents;

/// <summary>
/// The one bot policy for proliferate (CR 701.34), shared by both bot agents
/// (the engine's <see cref="HeuristicBotAgent"/> and the client's bot) and by
/// the primitive when no agent is asked. A candidate is chosen when one more
/// counter of each kind it has helps the chooser:
/// <list type="bullet">
///   <item>its own permanents and itself when their counters help their
///   holder (+1/+1, loyalty, charge, energy, experience and the rest);</item>
///   <item>an opponent's permanents and the opponent when their counters
///   harm their holder (-1/-1, -0/-1, stun, time, poison).</item>
/// </list>
/// Each counter kind scores +1 when it helps its holder and -1 when it harms
/// it. The candidate is chosen when the total favours the chooser.
/// </summary>
public static class ProliferatePolicy
{
    /// <summary>Counter kinds whose holder is worse off with one more.</summary>
    public static readonly IReadOnlySet<CounterType> HarmfulToHolder = new HashSet<CounterType>
    {
        CounterType.MinusOneMinusOne,
        CounterType.MinusZeroMinusOne,
        CounterType.Stun,
        CounterType.Time,
        CounterType.Poison,
    };

    /// <summary>
    /// Answer a proliferate prompt (<see cref="BotIntent.Proliferate"/> with a
    /// <see cref="ChoiceRequest.Chooser"/>). Returns false for any other request.
    /// </summary>
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Intent.HasAny(BotIntent.Proliferate) || request.Chooser is not { } chooser)
        {
            answer = Array.Empty<object>();
            return false;
        }
        answer = Choose(chooser, request.Candidates ?? Array.Empty<object>());
        return true;
    }

    /// <summary>The candidates that one more counter of each kind helps
    /// <paramref name="chooser"/> to add to.</summary>
    public static IReadOnlyList<object> Choose(Player chooser, IReadOnlyList<object> candidates)
    {
        ArgumentNullException.ThrowIfNull(chooser);
        ArgumentNullException.ThrowIfNull(candidates);
        return candidates.Where(c => GainFor(chooser, c) > 0).ToList();
    }

    private static int GainFor(Player chooser, object candidate)
    {
        var (holder, kinds) = candidate switch
        {
            Permanent permanent => (permanent.Controller ?? permanent.Owner,
                permanent.Counters.All.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList()),
            Player player => (player, player.AllCounters.Keys.ToList()),
            _ => ((Player?)null, new List<CounterType>()),
        };
        if (holder == null) return 0;
        var forHolder = kinds.Sum(k => HarmfulToHolder.Contains(k) ? -1 : 1);
        return ReferenceEquals(holder, chooser) ? forHolder : -forHolder;
    }
}
