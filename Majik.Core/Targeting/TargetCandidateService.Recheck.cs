using System;
using System.Linq;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    /// <summary>
    /// #4403 — CR 608.2b / 115.1: whether <paramref name="target"/> still meets
    /// a target request whose pool is read from its description, as its spell
    /// or ability resolves. The test is membership in the very pool the
    /// request was offered when the target was chosen
    /// (<see cref="GatherCandidates(string?, GameContext, Player, int?)"/>,
    /// through <see cref="TargetCollection"/>'s live pool), evaluated now and
    /// for <paramref name="controller"/>: one predicate for the choice and the
    /// recheck, so they cannot drift. A target that untapped, left combat, had
    /// its power or toughness pass the rider's bound, changed colour or
    /// controller, or stopped being of the named type is no longer legal.
    /// <para>Each target is judged on its own (CR 608.2b: "a target that's no
    /// longer legal"). A rider on the targets together ("with different mana
    /// value", <see cref="WithoutSetRiderRepeats"/>) is a rule for choosing
    /// them (CR 601.2c) and is not rechecked here. "With a single target"
    /// (CR 115.7) is a characteristic of each target spell or ability and is
    /// rechecked.</para>
    /// <para>Returns null when the request is not read from its description
    /// (it brings its own pool or a candidate gatherer, which the caller
    /// judges, or its description names no category): this check has no
    /// say.</para>
    /// </summary>
    /// <param name="x">The X announced for the spell (CR 601.2b), for a
    /// "mana value X" rider; null when it has none.</param>
    public static bool? StillMeetsTextReadRequest(
        TargetRequest request, object target, GameContext game, Player controller, int? x)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(controller);
        if (!IsTextReadRequest(request)) return null;
        return GatherCandidates(request.Description, game.AsSeenBy(controller), controller, x)
            .Any(c => Majik.Core.Stack.StackEntry.SameTarget(c, target));
    }

    /// <summary>A request whose candidates come from its description alone:
    /// no pool and no gatherer of its own (<see cref="TargetCollection"/>'s
    /// live-pool fallback), and a description that names a category.</summary>
    internal static bool IsTextReadRequest(TargetRequest request) =>
        request.CandidateGatherer is null
        && request.RebindableGatherer is null
        && request.LegalCandidates.Count == 0
        && Classify(request.Description) != TargetCategory.None;
}
