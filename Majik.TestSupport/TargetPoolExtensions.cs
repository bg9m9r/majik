using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.TestSupport;

/// <summary>
/// #4602 — what a target requirement offers, read the way the engine reads it:
/// <see cref="TargetEvaluator"/> over the request's <see cref="TargetSpec"/>
/// (CR 601.2c, 602.2b, 603.3d). A test of a card's candidates asks this, not a
/// field of the request: a request that declares a spec has no pool or
/// gatherer of its own to read.
/// </summary>
public static class TargetPoolExtensions
{
    /// <summary>The candidates <paramref name="request"/> offers the player
    /// <paramref name="ctx"/> is seen by ("you", CR 109.5), for a spell or
    /// ability of <paramref name="source"/> (what "another" excludes).</summary>
    public static IReadOnlyList<object> CandidatesIn(this TargetRequest request, GameContext ctx, object? source = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(ctx);
        return TargetEvaluator.Candidates(request.Spec, ctx, new TargetChooser(ctx.Self, source));
    }
}
