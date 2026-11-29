using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Stack;

namespace Majik.Core.Players.Agents;

/// <summary>
/// #3667 — keeps a bot's label-based default target inside the engine's legal
/// pool. The bots guess a target from the request's label ("any target" → the
/// opponent, "spell" → the top of the stack); with a synthesized pool on the
/// request (<see cref="TargetRequest.CandidatesSynthesized"/>) the guess is
/// kept only when it is legal, and otherwise replaced by a legal one.
/// </summary>
public static class TargetPoolDefaults
{
    /// <summary>The label's <paramref name="guess"/> when it is in the pool and
    /// not already picked; otherwise, for a pool of spells or abilities, the
    /// opponent's topmost one (CR 405.1: last in is first out); otherwise the
    /// first pool member <paramref name="self"/> does not control. Null when
    /// only <paramref name="self"/>'s spells and abilities remain (a bot does
    /// not counter its own). Without a synthesized pool the guess is returned
    /// unchanged.</summary>
    public static object? WithinPool(object? guess, TargetRequest request, IReadOnlyCollection<object> picked, Player self)
    {
        if (!request.CandidatesSynthesized) return guess;
        var pool = request.LegalCandidates
            .Where(c => !picked.Contains(c, ReferenceEqualityComparer.Instance))
            .ToList();
        if (guess != null && pool.Contains(guess, ReferenceEqualityComparer.Instance)) return guess;

        var stackObjects = pool.OfType<IStackObject>().ToList();
        if (stackObjects.Count > 0)
        {
            return stackObjects.LastOrDefault(o => !ReferenceEquals(o.Controller, self))
                ?? pool.FirstOrDefault(c => c is not IStackObject);
        }

        return pool.FirstOrDefault(c => !IsSelfSide(c, self)) ?? pool.FirstOrDefault();
    }

    /// <summary>False when a required target of a non-modal spell can only be
    /// one of <paramref name="ctx"/>'s own player's spells or abilities: legal,
    /// but a bot does not counter its own (and would otherwise cast it only to
    /// have the cast reversed for want of a target it will choose).</summary>
    public static bool HasOpposingStackTarget(Majik.Core.Game.SpellDefinition definition, Majik.Core.Game.GameContext ctx)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(ctx);
        if (definition.Modes.Count > 0) return true;
        foreach (var request in definition.TargetRequests)
        {
            if (request.MinTargets <= 0) continue;
            var pool = Majik.Core.Targeting.TargetCollection.ResolveLivePool(request, ctx, synthesizeWhenEmpty: true);
            if (pool.Count == 0 || !pool.All(o => o is IStackObject)) continue;
            if (!pool.OfType<IStackObject>().Any(o => !ReferenceEquals(o.Controller, ctx.Self))) return false;
        }
        return true;
    }

    private static bool IsSelfSide(object c, Player self) => c switch
    {
        Player p => ReferenceEquals(p, self),
        Permanent perm => ReferenceEquals(perm.Controller, self),
        ICard card => ReferenceEquals(card.Owner, self),
        _ => false,
    };
}