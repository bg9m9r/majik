using Majik.Core.Abilities;

namespace Majik.Core.Effects;

/// <summary>
/// Central registry of replacement effects. Callers about to apply an
/// effect to game state instead build an intent object and pass it
/// through <see cref="Apply{TIntent}"/>; the bus mutates or cancels it
/// before the caller commits.
///
/// CR 616.1 — when several apply to one event, the affected player (or the
/// affected object's controller) chooses the order; this bus is the one place
/// that decides when they are asked, for every kind of event
/// (<see cref="Choices{TIntent}"/>). A "can't" comes first (CR 614.17), and
/// each effect applies at most once per event (CR 616.1f, tracked by
/// <c>Tag</c>).
/// </summary>
public sealed class ReplacementBus
{
    private readonly List<object> _effects = new();
    private readonly List<IDamagePreventionSuppressor> _suppressors = new();

    /// <summary>
    /// CR 616.1 — asks the affected player which of several replacement orders
    /// with different results to apply: the player, and one description per
    /// order, best for them first; the answer is its index. The game running
    /// this bus sets it. Null (no game): the first order is taken.
    /// </summary>
    public Func<Majik.Core.Players.Player, IReadOnlyList<string>, int>? OrderChooser { get; set; }

    /// <summary>
    /// CR 903.9b — how a replacement applied by synchronous code puts a
    /// question that no move may leave unasked
    /// (<see cref="IReplacementEffect{TIntent}.AsksOnEveryPath"/>): the game
    /// runs the question and its thread waits for the answer, as for
    /// <see cref="OrderChooser"/>. The game running this bus sets it. Null (no
    /// game is running): nobody can be asked, and such a replacement is not
    /// applied.
    /// </summary>
    public Func<Func<CancellationToken, Task<bool>>, bool>? AskNow { get; set; }

    /// <summary>CR 615.12 — register a "damage can't be prevented" effect.
    /// While it covers a damage event, prevention effects are skipped for it.</summary>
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

    internal bool Has<TIntent>() where TIntent : class => _effects.Exists(e => e is IReplacementEffect<TIntent>);

    // CR 614.12. The legacy front factory and its binders have finished. Keep the
    // registration order and let the same face wrapper judge every intent type.
    internal void BindToPrintedFace(int start, Cards.Card card, int ordinal)
    {
        for (int i = start; i < _effects.Count; i++)
            if (_effects[i] is IReplacementEffect effect and not Definitions.IFaceReplacement)
                _effects[i] = effect.OnPrintedFace(card, ordinal);
    }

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

    /// <summary>CR 614.17 — whether a "can't" stops <paramref name="intent"/>
    /// from happening at all. Nothing is applied: for a rule that asks before
    /// it acts (a cost that can't be paid, CR 119.8).</summary>
    public bool Prohibits<TIntent>(TIntent intent) where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        return ApplicableNow(intent, Array.Empty<object>()).Any(e => e.IsProhibition);
    }

    /// <summary>
    /// Push an intent through the bus, in the order the affected player picks
    /// when it matters (CR 616.1, <see cref="OrderChooser"/>). Returns the
    /// transformed intent, or null if a replacement cancelled it.
    /// </summary>
    public TIntent? Apply<TIntent>(TIntent intent) where TIntent : class
    {
        if (intent == null) return null;
        var choices = Choices(intent);
        var pick = choices.Count > 1 && OrderChooser is { } choose && Affected(intent) is { } affected
            ? choose(affected, Labels(choices))
            : 0;
        return Run(intent, OrderAt(choices, pick), skipChoices: false, onSkipped: null);
    }

    /// <summary>
    /// #3929 — <see cref="Apply{TIntent}"/> for a move that cannot ask a
    /// player (a synchronous direct add): replacements that need a choice
    /// (<see cref="IReplacementEffect{TIntent}.RequiresChoice"/>) take
    /// <see cref="IReplacementEffect{TIntent}.IfNotAsked"/> (the "if you
    /// don't" branch, or nothing) and are reported to
    /// <paramref name="onSkipped"/>; the rest
    /// apply in the order best for the affected player (CR 616.1).
    /// </summary>
    public TIntent? ApplyWithoutChoices<TIntent>(TIntent intent, Action<object>? onSkipped = null)
        where TIntent : class =>
        intent == null ? null : Run(intent, OrderAt(Choices(intent), 0), skipChoices: true, onSkipped);

    /// <summary>
    /// #4425 — CR 616.1: <see cref="Apply{TIntent}"/> with a given order. At
    /// each step the applicable replacement that comes first in
    /// <paramref name="order"/> is applied; one the order does not name falls
    /// back to registration order.
    /// </summary>
    public TIntent? ApplyInOrder<TIntent>(TIntent intent, IReadOnlyList<IReplacementEffect<TIntent>> order)
        where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(order);
        return Run(intent, order, skipChoices: false, onSkipped: null);
    }

    /// <summary>
    /// PLAN 08 — async twin of <see cref="Apply{TIntent}"/>: the affected
    /// player is asked through <paramref name="ctx"/>, and each effect's
    /// <see cref="IReplacementEffect{TIntent}.ReplaceAsync"/> is awaited, so a
    /// prompting replacement (shock land, Mox Diamond, Dredge) never blocks a
    /// thread on a sync-over-async bridge.
    /// </summary>
    public async ValueTask<TIntent?> ApplyAsync<TIntent>(TIntent intent, ResolutionContext ctx)
        where TIntent : class
    {
        if (intent == null) return null;
        ArgumentNullException.ThrowIfNull(ctx);

        var choices = Choices(intent);
        var pick = 0;
        if (choices.Count > 1 && Affected(intent) is { } affected)
        {
            if (ctx.Game != null && ctx.DecisionsOf(affected) is { } decisions)
            {
                pick = (await decisions.Ask(
                    new Majik.Core.Decisions.ChooseOption(
                        affected,
                        new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.ReplacementOrder) { View = ctx.Game },
                        Labels(choices)),
                    ctx.Ct).ConfigureAwait(false))[0];
            }
            else if (OrderChooser is { } choose)
                pick = choose(affected, Labels(choices));
        }

        var order = OrderAt(choices, pick);
        var history = new List<object>();
        var oneShotFired = new List<object>();
        var current = intent;
        while (current != null)
        {
            var applicable = ApplicableNow(current, history);
            if (applicable.Count == 0) break;
            var eff = Next(order, applicable);
            var cant = eff.IsProhibition;
            var next = await eff.ReplaceAsync(current, history, ctx).ConfigureAwait(false);
            history.Add(eff.Tag ?? eff);
            if (eff.OneShot) oneShotFired.Add(eff);
            current = next;
            if (cant) break;
        }

        foreach (var o in oneShotFired) _effects.Remove(o);
        return current;
    }

    private TIntent? Run<TIntent>(
        TIntent intent, IReadOnlyList<IReplacementEffect<TIntent>> order, bool skipChoices, Action<object>? onSkipped)
        where TIntent : class
    {
        var history = new List<object>();
        var oneShotFired = new List<object>();
        TIntent? current = intent;
        while (current != null)
        {
            var applicable = ApplicableNow(current, history);
            if (applicable.Count == 0) break;
            var eff = Next(order, applicable);
            if (skipChoices && eff.RequiresChoice && !eff.AsksOnEveryPath)
            {
                // Not asked: the "if you don't" branch where the text has one
                // (CR 614.1c), otherwise not applied; reported either way.
                var unasked = eff.IfNotAsked(current, history);
                history.Add(eff.Tag ?? eff);
                onSkipped?.Invoke(eff);
                current = unasked;
                continue;
            }

            var cant = eff.IsProhibition; // read first: applying it may change it
            var next = eff.Replace(current, history);
            history.Add(eff.Tag ?? eff);
            if (eff.OneShot) oneShotFired.Add(eff);
            current = next;
            if (cant) break; // CR 614.17 — what can't happen is not replaced
        }

        foreach (var o in oneShotFired) _effects.Remove(o);
        return current;
    }

    /// <summary>The applicable replacement that comes first in the chosen
    /// order; without one, the first registered.</summary>
    private static IReplacementEffect<TIntent> Next<TIntent>(
        IReadOnlyList<IReplacementEffect<TIntent>> order, List<IReplacementEffect<TIntent>> applicable)
        where TIntent : class =>
        order.FirstOrDefault(applicable.Contains) ?? applicable[0];

    /// <summary>
    /// CR 616.1 — the replacements that can be applied to
    /// <paramref name="intent"/> right now, in registration order, leaving out
    /// those already in <paramref name="history"/> (each applies once). A
    /// "can't" among them is all there is (CR 614.17).
    /// </summary>
    private List<IReplacementEffect<TIntent>> ApplicableNow<TIntent>(TIntent intent, IReadOnlyList<object> history)
        where TIntent : class
    {
        // CR 615.12 — where damage can't be prevented, prevention effects are
        // skipped; other replacement effects still apply.
        var unpreventable = intent is DamageIntent damage && CantBePrevented(damage);
        var result = new List<IReplacementEffect<TIntent>>();
        foreach (var raw in RuleEffects<TIntent>().Concat(_effects.ToList()))
        {
            if (raw is not IReplacementEffect<TIntent> eff) continue;
            if (AlreadyApplied(eff, history)) continue;
            if (unpreventable && eff is IDamagePrevention) continue;
            if (!eff.Applies(intent, history)) continue;
            result.Add(eff);
        }

        return result.Any(e => e.IsProhibition) ? result.Where(e => e.IsProhibition).ToList() : result;
    }

    /// <summary>CR 614.5 — whether <paramref name="eff"/> has had its turn
    /// with this event. One that may apply more than once (CR 903.9b) has had
    /// it only while it is the last one applied: once another replacement has
    /// changed the event, it is looked at again.</summary>
    private static bool AlreadyApplied<TIntent>(IReplacementEffect<TIntent> eff, IReadOnlyList<object> history)
        where TIntent : class
    {
        var key = (object?)eff.Tag ?? eff;
        if (!history.Contains(key)) return false;
        return !eff.MayApplyMoreThanOnce || Equals(history[^1], key);
    }

    /// <summary>
    /// CR 616.1 — the orders the affected player chooses among: one for each
    /// different thing that can happen, best for them first. Fewer than two
    /// means there is nothing to choose. Empty also when a replacement that
    /// asks a player applies: it is applied in turn and asks for itself.
    /// </summary>
    public IReadOnlyList<ReplacementChoice<TIntent>> Choices<TIntent>(TIntent intent) where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        // A choice needs two replacements; a lone one is not even previewed.
        if (intent is not IReplaceableEvent happening
            || _effects.OfType<IReplacementEffect<TIntent>>()
                .Concat(RuleEffects<TIntent>().OfType<IReplacementEffect<TIntent>>()
                    .Where(r => r.Applies(intent, Array.Empty<object>())))
                .Take(2).Count() < 2)
        {
            return Array.Empty<ReplacementChoice<TIntent>>();
        }

        return Orders(intent)
            .Select(o => (
                Order: o,
                Outcome: (o.Result as IReplaceableEvent)?.Outcome ?? happening.CancelledOutcome,
                Preference: (o.Result as IReplaceableEvent)?.Preference ?? happening.CancelledPreference,
                Besides: o.Instead.Count == 0 ? "" : $" ({string.Join(", ", o.Instead)})"))
            .GroupBy(o => o.Outcome + o.Besides)
            .Select(g => g.First())
            .OrderByDescending(o => o.Preference)
            .ThenBy(o => o.Order.Instead.Count)
            .Select(o => new ReplacementChoice<TIntent>(
                $"{string.Join(", then ", o.Order.Effects.Select(SourceName))}: {o.Outcome}{o.Besides}",
                o.Order.Effects))
            .ToList();
    }

    private static Majik.Core.Players.Player? Affected(object intent) => (intent as IReplaceableEvent)?.AffectedPlayer;

    private static IReadOnlyList<string> Labels<TIntent>(IReadOnlyList<ReplacementChoice<TIntent>> choices)
        where TIntent : class =>
        choices.Select(c => c.Label).ToList();

    private static IReadOnlyList<IReplacementEffect<TIntent>> OrderAt<TIntent>(
        IReadOnlyList<ReplacementChoice<TIntent>> choices, int pick) where TIntent : class =>
        choices.Count == 0
            ? Array.Empty<IReplacementEffect<TIntent>>()
            : choices[pick >= 0 && pick < choices.Count ? pick : 0].Effects;

    // A replacement with no card to name (a spell's shield) reads as its
    // class name in words.
    private static string SourceName(object effect) =>
        (effect as IReplacementSource)?.SourceName
        ?? System.Text.RegularExpressions.Regex.Replace(
            effect.GetType().Name.Split('`')[0], "(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");

    /// <summary>
    /// #4425 — CR 616.1: every order in which the replacements could be applied
    /// to <paramref name="intent"/>. After each one is applied the applicable
    /// set is checked again (CR 616.1f), so an order is a path through those
    /// choices; each ends in its result (null: the event was cancelled).
    /// Nothing is changed: only <see cref="IReplacementEffect{TIntent}.Preview"/>
    /// is evaluated. Orders that reach the same event with the same
    /// replacements used continue identically, so only the first is followed
    /// (#4428): every distinct result is still listed, however many
    /// replacements apply. At most <paramref name="maxOrders"/> are listed.
    /// Empty when a replacement that asks a player applies to the event as it
    /// starts: what it does cannot be known before it asks. One that comes to
    /// apply only after others ends that order where it would ask (#4768).
    /// </summary>
    public IReadOnlyList<ReplacementOrder<TIntent>> Orders<TIntent>(TIntent intent, int? maxOrders = 120)
        where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        var orders = new List<ReplacementOrder<TIntent>>();
        var path = new List<IReplacementEffect<TIntent>>();
        var besides = new List<string>();
        var history = new List<object>();
        var used = new List<object>();
        var reached = new HashSet<(string Used, TIntent Event)>();
        var asks = false;

        string UsedKey() => string.Join(',', history.Select(h => used.IndexOf(h)).Order())
            + "|" + string.Join('|', besides.Order(StringComparer.Ordinal));

        void Add(TIntent? result) =>
            orders.Add(new ReplacementOrder<TIntent>(path.ToList(), result) { Instead = besides.ToList() });

        void Walk(TIntent current)
        {
            if (asks || orders.Count >= maxOrders) return;
            if (!reached.Add((UsedKey(), current))) return;
            var applicable = ApplicableNow(current, history);
            if (applicable.Count == 0)
            {
                Add(current);
                return;
            }

            if (applicable.Any(e => e.RequiresChoice))
            {
                // What it does is not known before it asks. At the start that
                // leaves nothing to order. Further on, the order ends here
                // with the event as it then is: the replacements applied on
                // the way are still the affected player's to order, and the
                // asking one is applied in its turn (CR 616.1f).
                if (path.Count == 0)
                {
                    asks = true;
                    return;
                }

                var then = applicable.Where(e => e.RequiresChoice).Select(e => e.Instead(current))
                    .FirstOrDefault(words => words != null);
                if (then != null) besides.Add(then);
                Add(current);
                if (then != null) besides.RemoveAt(besides.Count - 1);
                return;
            }

            foreach (var eff in applicable)
            {
                if (asks || orders.Count >= maxOrders) return;
                var instead = eff.Instead(current);
                var next = eff.Preview(current, history);
                var tag = eff.Tag ?? eff;
                if (!used.Contains(tag)) used.Add(tag);
                history.Add(tag);
                path.Add(eff);
                if (instead != null) besides.Add(instead);
                if (next == null || eff.IsProhibition) Add(next);
                else Walk(next);
                if (instead != null) besides.RemoveAt(besides.Count - 1);
                path.RemoveAt(path.Count - 1);
                history.RemoveAt(history.Count - 1);
            }
        }

        Walk(intent);
        return asks ? Array.Empty<ReplacementOrder<TIntent>>() : orders;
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
    where TIntent : class
{
    /// <summary>What the replacements on the way do besides changing the event
    /// (<see cref="IReplacementEffect{TIntent}.Instead"/>).</summary>
    public IReadOnlyList<string> Instead { get; init; } = Array.Empty<string>();
}

/// <summary>CR 616.1 — one order the affected player can pick: what they read,
/// and the replacements in that order.</summary>
public sealed record ReplacementChoice<TIntent>(
    string Label,
    IReadOnlyList<IReplacementEffect<TIntent>> Effects)
    where TIntent : class;
