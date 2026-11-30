using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// CR 603.12 — what a "[you may] &lt;action&gt;. When you do, &lt;trigger&gt;"
/// trades, carried on its "you may" question (<see cref="ChoiceRequest.Trade"/>)
/// so a decision-maker can weigh it: the permanents the action could take
/// from <paramref name="Controller"/> (a sacrifice's choices; empty when the
/// action costs no permanent) and the targets the reflexive trigger would
/// choose when it is put on the stack. A person sees only the question.
/// </summary>
public sealed record ReflexiveTrade(
    Player Controller,
    IReadOnlyList<Permanent> GivesUp,
    IReadOnlyList<TargetRequest> TriggerTargets);

/// <summary>
/// The one bot policy for giving up a permanent of your own, shared by both
/// bot agents (the engine's <see cref="HeuristicBotAgent"/> and the client's
/// bot): which permanent to sacrifice when a prompt carries
/// <see cref="BotIntent.Sacrifice"/>, and whether to take a reflexive trade
/// (<see cref="ReflexiveTrade"/>).
/// <list type="bullet">
///   <item>The permanent given up is the least valuable one
///   (<see cref="LeastValuableFirst{T}"/>).</item>
///   <item>A reflexive trade whose trigger is hostile (removal, damage, bounce,
///   discard) is declined when no opponent's object can be its target: the
///   trigger would have to hit the bot's own permanent or would do nothing
///   (CR 603.3d), so the sacrifice buys nothing.</item>
///   <item>When it gives up a permanent, it is taken only when the best
///   opposing target is worth at least the cheapest permanent given up.</item>
/// </list>
/// </summary>
public static class SacrificeTradePolicy
{
    /// <summary>Target intents that harm what they hit: only an opponent's
    /// object is worth aiming them at.</summary>
    public const BotIntent HostileIntents =
        BotIntent.Removal | BotIntent.Burn | BotIntent.Bounce | BotIntent.Discard
        | BotIntent.HandHate | BotIntent.Wrath | BotIntent.Counter;

    /// <summary>A hit on a player (damage, a discard) is worth about a cheap
    /// creature.</summary>
    private const int PlayerTargetValue = 4;

    /// <summary>
    /// Candidates to give up, least valuable first: noncreatures before
    /// creatures, tokens before cards, cheapest mana value first, and
    /// <paramref name="source"/> (the ability's own source) last. The bot
    /// gives up the first; a person sees this order.
    /// </summary>
    public static List<T> LeastValuableFirst<T>(IEnumerable<T> eligible, object? source = null) where T : Permanent =>
        eligible
            .OrderBy(p => ReferenceEquals(p, source))
            .ThenBy(p => p.HasType(CardType.Creature))
            .ThenBy(p => !p.IsToken)
            .ThenBy(p => ManaCost.Parse(p.ManaCost ?? "").TotalValue)
            .ToList();

    /// <summary>A rough worth of an object to its controller, for comparing
    /// what a trade gives up with what it removes.</summary>
    public static int Value(object o) => o switch
    {
        Player => PlayerTargetValue,
        Permanent p => ManaCost.Parse(p.ManaCost ?? "").TotalValue * 2
            + (p.IsToken ? 0 : 2)
            + (p is Creature c ? Math.Max(0, c.Power) + Math.Max(0, c.Toughness) : 0)
            + (p.HasSupertype(CardSupertype.Legendary) ? 2 : 0)
            + (p is Planeswalker pw ? 4 + Math.Max(0, pw.Loyalty) : 0),
        ICard card => CardValue(card),
        _ => 0,
    };

    /// <summary>A rough worth of a card as a card (in a hand, library or
    /// graveyard), from its mana value, whatever its type.</summary>
    public static int CardValue(ICard card) => ManaCost.Parse(card.ManaCost ?? "").TotalValue * 2;

    /// <summary>Whether to answer yes to a reflexive "you may" (see the class
    /// summary).</summary>
    public static bool AcceptsTrade(GameContext? ctx, ReflexiveTrade trade)
    {
        ArgumentNullException.ThrowIfNull(trade);
        if (ctx is null) return true;
        var bestHostileTarget = -1;
        foreach (var request in trade.TriggerTargets)
        {
            if (request.MinTargets <= 0) continue;
            var candidates = request.ResolveCandidates(ctx);
            var hostile = request.Intent.HasAny(HostileIntents);
            var usable = hostile
                ? candidates.Where(c => !IsControlledBy(c, trade.Controller)).ToList()
                : candidates.ToList();
            // No legal target (CR 603.3d) or only our own for a hostile
            // trigger: the action would buy nothing, or hurt us.
            if (usable.Count == 0) return false;
            if (hostile) bestHostileTarget = Math.Max(bestHostileTarget, usable.Max(Value));
        }
        if (trade.GivesUp.Count == 0 || bestHostileTarget < 0) return true;
        return bestHostileTarget >= trade.GivesUp.Min(Value);
    }

    /// <summary>
    /// The policy's answer to <paramref name="request"/> when it applies: a
    /// yes/no carrying a <see cref="ChoiceRequest.Trade"/>, or a pick of
    /// permanents to sacrifice (<see cref="BotIntent.Sacrifice"/>). Returns
    /// false when the request is not one this policy decides.
    /// </summary>
    public static bool TryChoose(GameContext? ctx, ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        var candidates = request.Candidates ?? Array.Empty<object>();
        if (request.Kind == ChoiceKind.YesNo && request.Trade is { } trade)
        {
            answer = AcceptsTrade(ctx, trade)
                ? (candidates.Count > 0 ? new[] { candidates[0] } : new object[] { true })
                : Array.Empty<object>();
            return true;
        }
        if (request.Kind is ChoiceKind.PickOne or ChoiceKind.PickN
            && request.Intent.HasAny(BotIntent.Sacrifice)
            && candidates.Count > 0 && candidates.All(c => c is Permanent))
        {
            var count = request.Kind == ChoiceKind.PickOne ? 1 : Math.Max(1, request.Min);
            answer = LeastValuableFirst(candidates.Cast<Permanent>())
                .Take(Math.Min(count, candidates.Count))
                .Cast<object>()
                .ToList();
            return true;
        }
        answer = Array.Empty<object>();
        return false;
    }

    private static bool IsControlledBy(object candidate, Player player) => candidate switch
    {
        Player p => ReferenceEquals(p, player),
        Permanent perm => ReferenceEquals(perm.Controller ?? perm.Owner, player),
        ICard card => ReferenceEquals(card.Owner, player),
        _ => false,
    };
}
