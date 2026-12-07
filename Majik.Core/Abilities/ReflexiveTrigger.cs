using Majik.Core.Cards;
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
    /// registered trigger manager it chooses its targets and resolves at once;
    /// with no game either, it resolves with none chosen (factories' resolver
    /// fallbacks), as the legacy direct-resolution path did.
    /// </summary>
    public static async ValueTask FireAsync(TriggeredAbility trigger, ResolutionContext rc)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        if (TriggerManagerRegistry.Get() is { } triggers && rc.Game is not null)
        {
            triggers.EnqueuePending(trigger);
            return;
        }
        // No trigger manager (a bare driver or a direct resolution): choose the
        // targets now, as putting it on the stack would (CR 603.3d: none to
        // choose, and it does nothing), then resolve it.
        if (trigger.TargetRequests.Count > 0 && rc.Game is not null)
        {
            var agent = rc.AgentFor(trigger.Controller);
            var chosen = await Targeting.TargetCollection.CollectAsync(
                trigger.TargetRequests, card: trigger.Source as ICard, rc.Game, agent,
                throwOnInsufficient: false, rc.Ct, chooser: trigger.Controller).ConfigureAwait(false);
            if (Enumerable.Range(0, trigger.TargetRequests.Count).Any(i =>
                    trigger.TargetRequests[i].MinTargets > 0 && (i >= chosen.Count || chosen[i].Count < trigger.TargetRequests[i].MinTargets)))
                return;
            trigger.SetChosenTargets(chosen);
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
    /// <paramref name="givesUp"/> lists the permanents the action could take
    /// from the controller (a sacrifice's choices); with the trigger's targets
    /// it is carried on the question as a <see cref="ReflexiveTrade"/>, so a
    /// bot declines a trade that buys nothing (<see cref="SacrificeTradePolicy"/>).
    /// </summary>
    public static async ValueTask<bool> WhenYouDoAsync(
        ResolutionContext rc,
        Player controller,
        bool may,
        string question,
        BotIntent intent,
        Func<ValueTask<bool>> action,
        Func<TriggeredAbility> trigger,
        Func<IReadOnlyList<Permanent>>? givesUp = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (may)
        {
            var agent = rc.AgentFor(controller);
            if (agent is not null)
            {
                // The trade is read from a preview of the trigger (its target
                // requests); the trigger fired below is built after the action.
                var trade = rc.Game is null
                    ? null
                    : new ReflexiveTrade(controller, givesUp?.Invoke() ?? Array.Empty<Permanent>(), trigger().TargetRequests);
                if (!await AskAsync(agent, rc, question, intent, trade).ConfigureAwait(false))
                    return false;
            }
        }
        if (!await action().ConfigureAwait(false)) return false;
        await FireAsync(trigger(), rc).ConfigureAwait(false);
        return true;
    }

    /// <summary>The "you may" question as a yes/no choice prompt, which a
    /// person sees and a bot answers by <paramref name="intent"/>. With no
    /// game (a direct-resolution test) the agent's plain yes/no answers.</summary>
    private static async ValueTask<bool> AskAsync(IPlayerAgent agent, ResolutionContext rc, string question, BotIntent intent, ReflexiveTrade? trade)
    {
        if (rc.Game is null) return await agent.ChooseOptionalAsync(question, intent, sourceCardName: null, rc.Ct).ConfigureAwait(false);
        var answer = await agent.ChooseAsync(rc.Game, new ChoiceRequest(
            Kind: ChoiceKind.YesNo,
            Description: question,
            Min: 0,
            Max: 1,
            Candidates: Array.Empty<object>(),
            Intent: intent,
            Optional: true,
            Trade: trade), rc.Ct).ConfigureAwait(false);
        return answer.Count > 0;
    }

    /// <summary>CR 608.2b — a target is still legal when its request would
    /// still offer it: its gatherer's pool, or (#4403) for a request read from
    /// its description, the pool it was chosen from, evaluated now for the
    /// ability's controller. A request with only a static pool is not
    /// re-checked.</summary>
    private static bool AnyChosenTargetStillLegal(IReadOnlyList<TargetRequest> requests, ResolutionContext rc)
    {
        var anyChosen = false;
        for (var i = 0; i < requests.Count && i < rc.ChosenTargets.Count; i++)
        {
            var chosen = rc.ChosenTargets[i];
            if (chosen.Count == 0) continue;
            anyChosen = true;
            if (rc.Game is null) return true;
            if (requests[i].CandidateGatherer is not { } gather)
            {
                if (chosen.Any(c => Majik.Core.Targeting.TargetCandidateService.StillMeetsTextReadRequest(
                        requests[i], c, rc.Game, rc.Controller, x: null) != false)) return true;
                continue;
            }
            var legal = gather(rc.Game.AsSeenBy(rc.Controller));
            if (chosen.Any(c => legal.Contains(c))) return true;
        }
        return !anyChosen;
    }
}
