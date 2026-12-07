using Majik.Core.Abilities;

namespace Majik.Core.Effects;

/// <summary>
/// Central registry of replacement effects. Callers about to apply an
/// effect to game state instead build an intent object and pass it
/// through <see cref="Apply{TIntent}"/>; the bus mutates or cancels it
/// before the caller commits.
///
/// CR 616 — when multiple replacements apply, the player affected chooses
/// the order. This MVP defers that choice: applies in registration order,
/// tracking which have fired (via `tag`) so each fires at most once per
/// intent. Phase 17.6 can add agent-driven ordering.
/// </summary>
public sealed class ReplacementBus
{
    private readonly List<object> _effects = new();
    private readonly List<IDamagePreventionSuppressor> _suppressors = new();

    /// <summary>CR 615.12 — register a "damage can't be prevented" effect.
    /// While it covers a damage event, prevention effects are skipped for it.</summary>
    /// <summary>
    /// CR 616.1 — asks the affected player which of several replacement orders
    /// with different results to apply: the player, and one description per
    /// order, best for them first; the answer is its index. The game running
    /// this bus sets it. Null (no game): the first order is taken.
    /// </summary>
    public Func<Majik.Core.Players.Player, IReadOnlyList<string>, int>? OrderChooser { get; set; }

    public void RegisterSuppressor(IDamagePreventionSuppressor suppressor)
    {
        ArgumentNullException.ThrowIfNull(suppressor);
        if (!_suppressors.Contains(suppressor)) _suppressors.Add(suppressor);
    }

    /// <summary>Remove a "damage can't be prevented" effect.</summary>
    public void UnregisterSuppressor(IDamagePreventionSuppressor suppressor) => _suppressors.Remove(suppressor);

    /// <summary>CR 615.12 — whether the damage of <paramref name="intent"/>
    /// can't be prevented.</summary>
    public bool CantBePrevented(DamageIntent intent) =>
        intent.CantBePrevented || _suppressors.ToList().Any(s => s.Suppresses(intent));

    /// <summary>Registered replacement effects (the double-registration
    /// guard and the card-build path compare counts, #3654 stage 1).</summary>
    public int Count => _effects.Count;

    /// <summary>The registered replacements for <typeparamref name="TIntent"/>
    /// (guard tests inspect what a card registered).</summary>
    public IReadOnlyList<IReplacementEffect<TIntent>> Registered<TIntent>() where TIntent : class =>
        _effects.OfType<IReplacementEffect<TIntent>>().ToList();

    public void Register<TIntent>(IReplacementEffect<TIntent> effect) where TIntent : class
    {
        if (effect == null) throw new ArgumentNullException(nameof(effect));
        _effects.Add(effect);
    }

    public void Unregister<TIntent>(IReplacementEffect<TIntent> effect) where TIntent : class
    {
        if (effect == null) return;
        _effects.Remove(effect);
    }

    /// <summary>#4006 — every registered replacement, whatever its intent
    /// (the card-build path moves what a factory registered onto the game's
    /// bus, <see cref="Majik.Core.CardData.CardBuildContext"/>).</summary>
    internal IReadOnlyList<object> All => _effects.ToList();

    /// <summary>#4006 — register a replacement whose intent type is known only
    /// at run time (one taken from <see cref="All"/>).</summary>
    internal void RegisterAny(object effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (!effect.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReplacementEffect<>)))
            throw new ArgumentException($"{effect.GetType().Name} is not a replacement effect.", nameof(effect));
        _effects.Add(effect);
    }

    /// <summary>#4006 — undo <see cref="RegisterAny"/>.</summary>
    internal void UnregisterAny(object effect) => _effects.Remove(effect);

    /// <summary>
    /// Find an already-registered <see cref="IReplacementEffect{TIntent}"/>
    /// whose <see cref="IReplacementEffect{TIntent}.Tag"/> matches
    /// <paramref name="tag"/> by reference equality, or null when no such
    /// effect is registered. Used by global-replacement factories
    /// (<see cref="FinalityCounterReplacement"/>) to make
    /// <c>Register</c> idempotent across factory calls without forcing
    /// callers to coordinate.
    /// </summary>
    public IReplacementEffect<TIntent>? FindByTag<TIntent>(object tag) where TIntent : class
    {
        if (tag == null) return null;
        return _effects
            .OfType<IReplacementEffect<TIntent>>()
            .FirstOrDefault(eff => ReferenceEquals(eff.Tag, tag));
    }

    /// <summary>
    /// Drop all replacement effects flagged as expiring at end of turn —
    /// per-turn shields like Fog ("prevent all combat damage this turn")
    /// and one-shot "prevent the next N damage this turn" effects.
    /// Called from <c>TurnDriver</c> during the cleanup step so the
    /// shield list parallels <see cref="ContinuousEffectsService.ExpireEndOfTurn"/>.
    /// </summary>
    public void ExpireEndOfTurn()
    {
        _effects.RemoveAll(e => e is IEndOfTurnExpirable eot && eot.ExpiresAtEndOfTurn);
        _suppressors.RemoveAll(s => s is IEndOfTurnExpirable eot && eot.ExpiresAtEndOfTurn);
    }

    /// <summary>#3892 — replacement effects that are rules of the game, not
    /// registered by a card: protection's damage prevention (CR 702.16e)
    /// applies on every bus, before the registered effects.</summary>
    private static IEnumerable<object> RuleEffects<TIntent>() where TIntent : class =>
        typeof(TIntent) == typeof(DamageIntent)
            ? new object[] { ProtectionDamagePrevention.Instance }
            : Array.Empty<object>();

    /// <summary>
    /// Push an intent through the bus. Returns transformed intent, or null
    /// if any replacement cancelled it. Each registered effect fires at
    /// most once per Apply call (CR 616.1c — self-replacement).
    /// </summary>
    public TIntent? Apply<TIntent>(TIntent intent) where TIntent : class =>
        Apply(intent, skipChoices: false, onSkipped: null);

    /// <summary>
    /// #3929 — <see cref="Apply{TIntent}"/> for a move that cannot ask a
    /// player (a synchronous direct add): replacements that need a choice
    /// (<see cref="IReplacementEffect{TIntent}.RequiresChoice"/>) are not
    /// applied and are reported to <paramref name="onSkipped"/>; the rest
    /// apply in the same order (CR 616.1).
    /// </summary>
    public TIntent? ApplyWithoutChoices<TIntent>(TIntent intent, Action<object>? onSkipped = null)
        where TIntent : class =>
        Apply(intent, skipChoices: true, onSkipped);

    private TIntent? Apply<TIntent>(TIntent intent, bool skipChoices, Action<object>? onSkipped)
        where TIntent : class
    {
        if (intent == null) return null;

        var history = new List<object>();
        var current = intent;
        // CR 615.12 — where damage can't be prevented, prevention effects are
        // skipped; other replacement effects still apply.
        var unpreventable = intent is DamageIntent damage && CantBePrevented(damage);
        var oneShotFired = new List<object>();

        while (true)
        {
            var fired = false;
            foreach (var raw in RuleEffects<TIntent>().Concat(_effects.ToList()))
            {
                if (raw is not IReplacementEffect<TIntent> eff) continue;
                // Each effect fires at most once per intent (CR 616.1c).
                if (history.Contains((object?)eff.Tag ?? eff)) continue;
                if (unpreventable && eff is IDamagePrevention) continue;
                if (!eff.Applies(current, history)) continue;
                if (skipChoices && eff.RequiresChoice)
                {
                    history.Add(eff.Tag ?? eff);
                    onSkipped?.Invoke(eff);
                    continue;
                }

                var next = eff.Replace(current, history);
                history.Add(eff.Tag ?? eff);
                if (eff.OneShot) oneShotFired.Add(eff);

                if (next == null)
                {
                    foreach (var o in oneShotFired) _effects.Remove(o);
                    return null;
                }

                current = next;
                fired = true;
                break;
            }

            if (!fired) break;
        }

        foreach (var o in oneShotFired) _effects.Remove(o);
        return current;
    }

    /// <summary>
    /// #4425 — CR 616.1: the replacements that apply to <paramref name="intent"/>
    /// right now, in registration order, leaving out those already in
    /// <paramref name="history"/> (CR 616.1c, each applies once).
    /// </summary>
    private List<IReplacementEffect<TIntent>> ApplicableNow<TIntent>(TIntent intent, IReadOnlyList<object> history)
        where TIntent : class
    {
        var unpreventable = intent is DamageIntent damage && CantBePrevented(damage);
        var result = new List<IReplacementEffect<TIntent>>();
        foreach (var raw in RuleEffects<TIntent>().Concat(_effects.ToList()))
        {
            if (raw is not IReplacementEffect<TIntent> eff) continue;
            if (history.Contains((object?)eff.Tag ?? eff)) continue;
            if (unpreventable && eff is IDamagePrevention) continue;
            if (!eff.Applies(intent, history)) continue;
            result.Add(eff);
        }
        return result;
    }

    /// <summary>
    /// #4425 — CR 616.1: every order in which the affected player could apply
    /// the replacements to <paramref name="intent"/>. After each one is applied
    /// the applicable set is checked again (CR 616.1e), so an order is a path
    /// through those choices; each ends in its result (null: the event was
    /// cancelled). Only the synchronous <see cref="IReplacementEffect{TIntent}.Replace"/>
    /// is evaluated, and nothing is changed: the caller applies the chosen
    /// order with <see cref="ApplyInOrder{TIntent}"/>. Orders that reach the
    /// same event with the same replacements used continue identically, so
    /// only the first is followed (#4428): every distinct result is still
    /// listed, however many replacements apply. At most
    /// <paramref name="maxOrders"/> are listed.
    /// </summary>
    public IReadOnlyList<ReplacementOrder<TIntent>> Orders<TIntent>(TIntent intent, int maxOrders = 120)
        where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        var orders = new List<ReplacementOrder<TIntent>>();
        var path = new List<IReplacementEffect<TIntent>>();
        var history = new List<object>();
        var used = new List<object>();
        var reached = new HashSet<(string Used, TIntent Event)>();

        string UsedKey() => string.Join(',', history.Select(h => used.IndexOf(h)).Order());

        void Walk(TIntent current)
        {
            if (orders.Count >= maxOrders) return;
            if (!reached.Add((UsedKey(), current))) return;
            var applicable = ApplicableNow(current, history);
            if (applicable.Count == 0)
            {
                orders.Add(new ReplacementOrder<TIntent>(path.ToList(), current));
                return;
            }
            foreach (var eff in applicable)
            {
                if (orders.Count >= maxOrders) return;
                var next = eff.Replace(current, history);
                var tag = eff.Tag ?? eff;
                if (!used.Contains(tag)) used.Add(tag);
                history.Add(tag);
                path.Add(eff);
                if (next == null) orders.Add(new ReplacementOrder<TIntent>(path.ToList(), null));
                else Walk(next);
                path.RemoveAt(path.Count - 1);
                history.RemoveAt(history.Count - 1);
            }
        }

        Walk(intent);
        return orders;
    }

    /// <summary>
    /// #4425 — CR 616.1: <see cref="Apply{TIntent}"/> with the affected
    /// player's order. At each step the applicable replacement that comes
    /// first in <paramref name="order"/> is applied; one the order does not
    /// name (none of its effects apply any more) falls back to registration
    /// order, as <see cref="Apply{TIntent}"/> does.
    /// </summary>
    public TIntent? ApplyInOrder<TIntent>(TIntent intent, IReadOnlyList<IReplacementEffect<TIntent>> order)
        where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(order);
        var history = new List<object>();
        var oneShotFired = new List<object>();
        var current = intent;
        while (true)
        {
            var applicable = ApplicableNow(current, history);
            if (applicable.Count == 0) break;
            var eff = order.FirstOrDefault(o => applicable.Contains(o)) ?? applicable[0];
            var next = eff.Replace(current, history);
            history.Add(eff.Tag ?? eff);
            if (eff.OneShot) oneShotFired.Add(eff);
            if (next == null)
            {
                foreach (var o in oneShotFired) _effects.Remove(o);
                return null;
            }
            current = next;
        }
        foreach (var o in oneShotFired) _effects.Remove(o);
        return current;
    }

    /// <summary>
    /// PLAN 08 — async twin of <see cref="Apply{TIntent}"/>. Pushes an intent
    /// through the bus, <c>await</c>ing each applicable effect's
    /// <see cref="IReplacementEffect{TIntent}.ReplaceAsync"/> off the live
    /// <paramref name="ctx"/> so prompting replacements (shock land, Mox
    /// Diamond, Dredge) genuinely await the agent instead of blocking a
    /// thread-pool thread on a sync-over-async bridge. Non-prompting
    /// replacements inherit the default <c>ReplaceAsync</c> shim over their
    /// synchronous <see cref="IReplacementEffect{TIntent}.Replace"/>, so this
    /// path produces identical results to <see cref="Apply{TIntent}"/> for
    /// every effect that does not override <c>ReplaceAsync</c>.
    /// Each registered effect fires at most once per call (CR 616.1c).
    /// </summary>
    public async ValueTask<TIntent?> ApplyAsync<TIntent>(TIntent intent, ResolutionContext ctx)
        where TIntent : class
    {
        if (intent == null) return null;
        ArgumentNullException.ThrowIfNull(ctx);

        var history = new List<object>();
        var current = intent;
        // CR 615.12 — where damage can't be prevented, prevention effects are
        // skipped; other replacement effects still apply.
        var unpreventable = intent is DamageIntent damage && CantBePrevented(damage);
        var oneShotFired = new List<object>();

        while (true)
        {
            var fired = false;
            foreach (var raw in RuleEffects<TIntent>().Concat(_effects.ToList()))
            {
                if (raw is not IReplacementEffect<TIntent> eff) continue;
                // Each effect fires at most once per intent (CR 616.1c).
                if (history.Contains((object?)eff.Tag ?? eff)) continue;
                if (unpreventable && eff is IDamagePrevention) continue;
                if (!eff.Applies(current, history)) continue;

                var next = await eff.ReplaceAsync(current, history, ctx).ConfigureAwait(false);
                history.Add(eff.Tag ?? eff);
                if (eff.OneShot) oneShotFired.Add(eff);

                if (next == null)
                {
                    foreach (var o in oneShotFired) _effects.Remove(o);
                    return null;
                }

                current = next;
                fired = true;
                break;
            }

            if (!fired) break;
        }

        foreach (var o in oneShotFired) _effects.Remove(o);
        return current;
    }
}

/// <summary>
/// #4425 — CR 616.1: one order in which replacement effects can be applied to
/// an event, and the event it ends as (null: cancelled). Listed by
/// <see cref="ReplacementBus.Orders{TIntent}"/>.
/// </summary>
public sealed record ReplacementOrder<TIntent>(
    IReadOnlyList<IReplacementEffect<TIntent>> Effects,
    TIntent? Result)
    where TIntent : class;
