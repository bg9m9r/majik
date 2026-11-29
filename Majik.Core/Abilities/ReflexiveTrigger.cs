using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 603.12 — a reflexive triggered ability: one that triggers on an action
/// taken while a spell or another ability resolves. Printed as "[You may] do
/// X. When you do, Y" or "When ... this way, Y". It is a separate ability, so:
/// <list type="bullet">
///   <item>it triggers only if the action happened (a declined "you may" and
///   an action that could not be done trigger nothing);</item>
///   <item>its source and controller are those of the spell or ability that
///   created it (CR 603.12, 113.7);</item>
///   <item>it waits in the pending queue and is put on the stack the next
///   time a player would receive priority (CR 603.3), so its targets are
///   chosen then, after the action, against the game state the action left
///   (a sacrificed creature is already in the graveyard), and a player can
///   respond to it;</item>
///   <item>a trigger that needs a target and has none is removed from the
///   stack (CR 603.3d), and one whose every target is illegal when it
///   resolves does nothing (CR 608.2b);</item>
///   <item>it is optional only where its own text says "you may".</item>
/// </list>
/// "If you do" is not a reflexive trigger: it is part of the same instruction
/// (CR 608.2c) and stays in the resolving ability.
/// </summary>
public static class ReflexiveTrigger
{
    /// <summary>
    /// Build a reflexive trigger. <paramref name="targets"/> are chosen when it
    /// is put on the stack; <paramref name="effects"/> run when it resolves,
    /// reading the chosen targets from the <see cref="ResolutionContext"/>, and
    /// do not run when every chosen target has become illegal (CR 608.2b).
    /// </summary>
    public static TriggeredAbility Create(
        object source,
        Player controller,
        string description,
        IEnumerable<IEffect> effects,
        IEnumerable<TargetRequest>? targets = null,
        OptionalTriggerPrompt? optional = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controller);
        var requests = targets?.ToList() ?? new List<TargetRequest>();
        var body = effects.ToList();
        var guarded = Fx.Inline(description, async rc =>
        {
            if (requests.Count > 0 && !AnyChosenTargetStillLegal(requests, rc)) return;
            foreach (var effect in body) await effect.ExecuteAsync(rc).ConfigureAwait(false);
        });
        return new TriggeredAbility(
            source,
            controller,
            Triggers.Never(), // it is fired by the action, never by an event (CR 603.12)
            effects: new[] { guarded },
            targetRequests: requests.Count > 0 ? requests : null,
            optionalPrompt: optional)
        {
            IsReflexive = true,
        };
    }

    /// <summary>
    /// The action happened: the trigger goes to the pending queue, to be put
    /// on the stack the next time a player would receive priority. Without a
    /// live game (a direct-resolution unit test) it resolves at once with no
    /// targets chosen, as the legacy path did.
    /// </summary>
    public static async ValueTask FireAsync(TriggeredAbility trigger, ResolutionContext rc)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        if (TriggerManagerRegistry.Get() is { } triggers && rc.Game is not null)
        {
            triggers.EnqueuePending(trigger);
            return;
        }
        await trigger.ResolveAsync(rc.Agent, rc.Game, rc.Ct).ConfigureAwait(false);
    }

    /// <summary>
    /// "[You may] &lt;action&gt;. When you do, &lt;trigger&gt;." When
    /// <paramref name="may"/> is set, the controller is asked
    /// <paramref name="question"/> first and may decline; then
    /// <paramref name="action"/> runs and reports whether it happened (a
    /// sacrifice with nothing to sacrifice did not). Only then is the trigger
    /// built and fired. Returns whether the action happened.
    /// </summary>
    public static async ValueTask<bool> WhenYouDoAsync(
        ResolutionContext rc,
        Player controller,
        bool may,
        string question,
        BotIntent intent,
        Func<ValueTask<bool>> action,
        Func<TriggeredAbility> trigger)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (may)
        {
            var agent = rc.Agent ?? AgentRegistry.Get(controller);
            if (agent is not null
                && !await agent.ChooseYesNoAsync(question, intent, rc.Ct).ConfigureAwait(false))
                return false;
        }
        if (!await action().ConfigureAwait(false)) return false;
        await FireAsync(trigger(), rc).ConfigureAwait(false);
        return true;
    }

    /// <summary>CR 608.2b — a target is still legal when its request would
    /// still offer it. A request with no gatherer is not re-checked.</summary>
    private static bool AnyChosenTargetStillLegal(IReadOnlyList<TargetRequest> requests, ResolutionContext rc)
    {
        var anyChosen = false;
        for (var i = 0; i < requests.Count && i < rc.ChosenTargets.Count; i++)
        {
            var chosen = rc.ChosenTargets[i];
            if (chosen.Count == 0) continue;
            anyChosen = true;
            if (requests[i].CandidateGatherer is not { } gather || rc.Game is null) return true;
            var legal = gather(rc.Game);
            if (chosen.Any(c => legal.Contains(c))) return true;
        }
        return !anyChosen;
    }
}
