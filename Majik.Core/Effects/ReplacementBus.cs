using Majik.Core.Decisions;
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
    private readonly Dictionary<object, Cards.Permanent> _staticOf = new(ReferenceEqualityComparer.Instance);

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
    /// <param name="staticOf">The permanent whose own static ability the effect comes from: it does not
    /// apply while the permanent has lost its abilities (CR 611.3, 613.1f). Null for any other effect.</param>
    internal void RegisterAny(object effect, Cards.Permanent? staticOf = null)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (!effect.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReplacementEffect<>)))
            throw new ArgumentException($"{effect.GetType().Name} is not a replacement effect.", nameof(effect));
        _effects.Add(effect);
        if (staticOf is not null) _staticOf[effect] = staticOf;
    }

    /// <summary>#4006 — undo <see cref="RegisterAny"/>.</summary>
    internal void UnregisterAny(object effect)
    {
        _effects.Remove(effect);
        _staticOf.Remove(effect);
    }

    private bool ItsAbilityIsLost(object effect) =>
        _staticOf.TryGetValue(effect, out var permanent) && permanent.HasLostItsOwnAbilities;

    /// <summary>CR 732.1 — while a cost is being paid, the "the next time" effects it used up
    /// (<see cref="Resume"/>); null otherwise.</summary>
    internal List<object>? UsedSince { get; set; }

    /// <summary>CR 732.1 — what used <paramref name="effect"/> up is undone.</summary>
    internal void Resume(object effect)
    {
        if (!_effects.Contains(effect)) _effects.Add(effect);
    }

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

    /// <summary>CR 614.17 — whether a "can't" stops <paramref name="intent"/>
    /// from happening at all. Nothing is applied: for a rule that asks before
    /// it acts (a cost that can't be paid, CR 119.8).</summary>
    public bool Prohibits<TIntent>(TIntent intent) where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        return ApplicableNow(intent, Array.Empty<object>()) is { Count: > 0 } eligible && eligible[0].IsProhibition;
    }

    /// <summary>
    /// Push an intent through the bus, in the order the affected player picks
    /// when it matters (CR 616.1, <see cref="OrderChooser"/>). Returns the
    /// transformed intent, or null if a replacement cancelled it.
    /// </summary>
    public TIntent? Apply<TIntent>(TIntent intent) where TIntent : class =>
        Run(intent);

    /// <summary>Apply a legacy move with no context for a replacement's own question.</summary>
    public TIntent? ApplyWithoutChoices<TIntent>(TIntent intent, Action<object>? onSkipped = null)
        where TIntent : class =>
        Run(intent, skipChoices: true, onSkipped: onSkipped);

    /// <summary>Apply a planned order, subject to the same eligibility and precedence as live choices.</summary>
    public TIntent? ApplyInOrder<TIntent>(TIntent intent, IReadOnlyList<IReplacementEffect<TIntent>> order)
        where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(order);
        return Run(intent, order);
    }

    public async ValueTask<TIntent?> ApplyAsync<TIntent>(TIntent intent, ResolutionContext ctx)
        where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var batch = ctx.EntryBatch;
        var completed = batch?.Resume(intent);
        if (completed is { Prohibited: true }) return (TIntent?)completed.Event;
        var application = new Application<TIntent>(this, intent, completed);
        Services.EntryBatch.ReplacementChain? chain = null;
        try
        {
            foreach (var step in application.Steps())
            {
                if (batch is not null) chain ??= batch.StartChain(intent, completed);
                if (step.NeedsOrder)
                {
                    var pick = ctx.DecisionsOf(step.Player!) is { } decisions
                        ? (await decisions.Ask(new ChooseOption(step.Player!,
                            new DecisionContext(DecisionReason.ReplacementOrder) { View = ctx.Game },
                            step.Labels), ctx.Ct).ConfigureAwait(false))[0]
                        : OrderChooser?.Invoke(step.Player!, step.Labels) ?? 0;
                    step.Choose(pick);
                }
                application.Current = await step.Effect.ReplaceAsync(step.Event, step.History, ctx).ConfigureAwait(false);
                if (chain is not null && (step.Effect.OneShot || chain.HasContributions))
                    chain.Save(application.Current, step.History, step.Effect.Tag ?? step.Effect, step.Effect.IsProhibition);
            }
        }
        finally { chain?.Dispose(); }
        return application.Current;
    }

    private TIntent? Run<TIntent>(TIntent intent, IReadOnlyList<IReplacementEffect<TIntent>>? plan = null,
        bool skipChoices = false, Action<object>? onSkipped = null) where TIntent : class
    {
        var application = new Application<TIntent>(this, intent);
        foreach (var step in application.Steps(plan, skipChoices))
        {
            if (step.NeedsOrder)
            {
                if (skipChoices && step.Event is ZoneMoveIntent { ToZone: Zones.ZoneType.Battlefield } entry)
                {
                    if (entry.Card is Cards.Permanent incoming) CopyGifts.AbandonEntry(incoming);
                    throw new Events.UnsupportedGameActionException(
                        $"Ordering replacements for {entry.Card.Name} requires an awaited battlefield entry.");
                }
                step.Choose(!skipChoices ? OrderChooser?.Invoke(step.Player!, step.Labels) ?? 0 : 0);
            }
            if (skipChoices && step.Effect.RequiresChoice && !step.Effect.AsksOnEveryPath)
            {
                application.Current = step.Effect.IfNotAsked(step.Event, step.History);
                onSkipped?.Invoke(step.Effect);
            }
            else application.Current = step.Effect.Replace(step.Event, step.History);
        }
        return application.Current;
    }

    // CR 614.5, 616.1a-f. Yield one eligible decision at a time. The caller supplies its
    // answer and replacement result before eligibility is calculated again.
    private sealed class Application<TIntent>(ReplacementBus bus, TIntent intent,
        Services.EntryBatch.ReplacementResult? completed = null) where TIntent : class
    {
        private List<object>? _applied = completed is null ? null : [.. completed.Applied];
        private IReadOnlyList<ReplacementChoice<TIntent>> _choices = [];
        public TIntent? Current { get; set; } = completed is null ? intent : (TIntent?)completed.Event;
        public TIntent Event => Current!;
        public IReplacementEffect<TIntent> Effect { get; private set; } = null!;
        public Players.Player? Player => Affected(Event);
        public bool NeedsOrder => _choices.Count > 1 && Player is not null;
        public IReadOnlyList<string> Labels => ReplacementBus.Labels(_choices);
        public IReadOnlyList<object> History => _applied ?? (IReadOnlyList<object>)Array.Empty<object>();
        public void Choose(int pick) => Effect = Pick(_choices, pick);

        public IEnumerable<Application<TIntent>> Steps(IReadOnlyList<IReplacementEffect<TIntent>>? plan = null,
            bool skipChoices = false)
        {
            while (Current is { } current && bus.ApplicableNow(current, History) is { } eligible)
            {
                Effect = eligible[0];
                _choices = [];
                if (eligible.Count > 1)
                {
                    if (plan is not null) Effect = plan.FirstOrDefault(eligible.Contains) ?? Effect;
                    else _choices = bus.ChoicesAt(current, History, eligible);
                }
                var prohibited = Effect.IsProhibition;
                var before = current as ZoneMoveIntent;
                var previousCopy = EntryCopy(before);
                yield return this;
                if (before?.ToZone == Zones.ZoneType.Battlefield && Current is ZoneMoveIntent after)
                    VerifyEntryStep(Effect.Step, before, after, previousCopy);
                if (Effect.OneShot && !(skipChoices && Effect.RequiresChoice && !Effect.AsksOnEveryPath))
                {
                    if (bus._effects.Remove(Effect)) bus.UsedSince?.Add(Effect);
                }
                if (prohibited) yield break;
                (_applied ??= []).Add(Effect.Tag ?? Effect);
            }
        }
    }

    private static CopyGifts? EntryCopy(ZoneMoveIntent? move) =>
        move is { ToZone: Zones.ZoneType.Battlefield, Card: Cards.Permanent { ActiveEffects.HasRegisteredCopyEffect: true } card }
            ? CopyGifts.Latest(card.ActiveEffects!, card, asEntering: true)?.Copy : null;

    private static void VerifyEntryStep(ReplacementStep step, ZoneMoveIntent before, ZoneMoveIntent after,
        CopyGifts? previousCopy)
    {
        if (after.ToZone != Zones.ZoneType.Battlefield) return;
        var required = before.Controller != after.Controller ? ReplacementStep.IncomingControl
            : !ReferenceEquals(previousCopy, EntryCopy(after)) ? ReplacementStep.EnterAsCopy
            : !before.EntersTransformed && after.EntersTransformed ? ReplacementStep.EnterBackFaceUp
            : ReplacementStep.Other;
        if (step > required)
            throw new InvalidOperationException($"Entry replacement declared {step} but changed the event at {required}.");
    }

    private List<IReplacementEffect<TIntent>>? ApplicableNow<TIntent>(TIntent intent, IReadOnlyList<object> history)
        where TIntent : class
    {
        var unpreventable = intent is DamageIntent damage && CantBePrevented(damage);
        List<IReplacementEffect<TIntent>>? result = null;
        var earliest = ReplacementStep.Other;
        var prohibited = false;
        var entering = intent is ZoneMoveIntent { ToZone: Zones.ZoneType.Battlefield } move
            && move.FromZone != Zones.ZoneType.Battlefield ? move.Card as Cards.Permanent : null;
        Layers.ObjectCharacteristics? entrant = null;
        bool readEntrant = false;

        void Consider(object raw, int registration = -1)
        {
            if (raw is not IReplacementEffect<TIntent> effect || AlreadyApplied(effect, history)
                || (unpreventable && effect is IDamagePrevention) || ItsAbilityIsLost(raw) || !effect.Applies(intent, history))
                return;

            if (entering is not null && ReferenceEquals(effect.EntryAbilitySource, entering))
            {
                if (entering.IsFaceDown) return;
                if (!readEntrant)
                {
                    entrant = Layers.Legacy.LegacyBoard.EntryCharacteristics((ZoneMoveIntent)(object)intent,
                        Layers.CharacteristicSet.Abilities, this);
                    readEntrant = true;
                }
                if (entrant is not null && !entrant.HasEntryAbility(registration)) return;
            }

            if (prohibited && !effect.IsProhibition) return;
            if (effect.IsProhibition ? !prohibited : effect.Step < earliest)
            {
                result?.Clear();
                earliest = effect.Step;
                prohibited = effect.IsProhibition;
            }

            if (prohibited || effect.Step == earliest)
                (result ??= []).Add(effect);
        }

        if (typeof(TIntent) == typeof(DamageIntent)) Consider(ProtectionDamagePrevention.Instance);
        if (entering is { MdfcState: not null }) Consider(Keywords.DayboundEntry.Instance);
        for (int i = 0; i < _effects.Count; i++) Consider(_effects[i], i);
        return result;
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
    /// means there is nothing to choose. An effect that asks a question is offered
    /// by name when its outcome cannot be previewed.
    /// </summary>
    public IReadOnlyList<ReplacementChoice<TIntent>> Choices<TIntent>(TIntent intent) where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        var eligible = ApplicableNow(intent, Array.Empty<object>());
        return eligible is { Count: > 1 } ? ChoicesAt(intent, Array.Empty<object>(), eligible) : [];
    }

    private IReadOnlyList<ReplacementChoice<TIntent>> ChoicesAt<TIntent>(
        TIntent intent, IReadOnlyList<object> history, List<IReplacementEffect<TIntent>> eligible) where TIntent : class
    {
        var (orders, complete) = PreviewOrders(intent, history, maxOrders: 120);
        if (intent is not IReplaceableEvent happening)
            return eligible.Select(effect => new ReplacementChoice<TIntent>(SourceName(effect), [effect])).ToArray();

        var outcomes = orders.Select(order => Describe(happening, order)).ToList();
        if (!complete)
        {
            // A prefix may say what happens before the next question, but
            // cannot rule out any of the choices at the current step.
            return eligible.Select(effect =>
            {
                var previews = outcomes.Where(outcome => ReferenceEquals(outcome.Order.Effects[0], effect))
                    .DistinctBy(outcome => outcome.Key).Take(2).ToArray();
                return previews.Length == 1
                    ? new ReplacementChoice<TIntent>(DescribeOrder(previews[0].Order, previews[0].Text), [effect])
                    : new ReplacementChoice<TIntent>(SourceName(effect), [effect]);
            }).ToArray();
        }
        // Identical words can describe using up different copies of the same shield.
        // Only a pure rewrite with the same resulting event proves the choices interchangeable.
        if (outcomes.DistinctBy(outcome => outcome.Key).Count() < 2 &&
            orders.All(order => order.Instead.Count == 0 && order.Effects.All(effect => !effect.OneShot))) return [];

        // Choose the next effect. A complete preview can describe the result
        // when that choice has only one possible continuation.
        return outcomes.OrderByDescending(outcome => outcome.Preference)
            .ThenBy(outcome => outcome.Order.Instead.Count)
            .GroupBy(outcome => outcome.Order.Effects[0])
            .Select(group =>
            {
                var first = group.First();
                var label = group.Select(outcome => outcome.Key).Distinct().Skip(1).Any()
                    ? SourceName(group.Key)
                    : DescribeOrder(first.Order, first.Text);
                return new ReplacementChoice<TIntent>(label, first.Order.Effects);
            }).ToArray();
    }

    private static string DescribeOrder<TIntent>(ReplacementOrder<TIntent> order, string outcome) where TIntent : class =>
        $"{string.Join(", then ", order.Effects.Select(SourceName))}: {outcome}";

    private static ((string Text, object? Detail) Key, string Text, int Preference, ReplacementOrder<TIntent> Order)
        Describe<TIntent>(IReplaceableEvent initial, ReplacementOrder<TIntent> order) where TIntent : class
    {
        var result = order.Result as IReplaceableEvent;
        var text = result?.Outcome ?? initial.CancelledOutcome;
        if (order.Instead.Count > 0) text += $" ({string.Join(", ", order.Instead)})";
        // The label already compares counter amounts by kind. The immutable bag's own
        // equality is by reference; compare the rest of the event as a value.
        object? detail = order.Result is ZoneMoveIntent move
            ? move with { CountersOnEnter = System.Collections.Immutable.ImmutableDictionary<Counters.CounterType, int>.Empty }
            : order.Result;
        return ((text, detail), text, result?.Preference ?? initial.CancelledPreference, order);
    }

    private static Majik.Core.Players.Player? Affected(object intent) => (intent as IReplaceableEvent)?.AffectedPlayer;

    private static IReadOnlyList<string> Labels<TIntent>(IReadOnlyList<ReplacementChoice<TIntent>> choices)
        where TIntent : class =>
        choices.Select(c => c.Label).ToList();

    private static IReplacementEffect<TIntent> Pick<TIntent>(
        IReadOnlyList<ReplacementChoice<TIntent>> choices, int index) where TIntent : class =>
        choices[index >= 0 && index < choices.Count ? index : 0].Effects[0];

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
    /// Paths that require an answer cannot be previewed.
    /// </summary>
    public IReadOnlyList<ReplacementOrder<TIntent>> Orders<TIntent>(TIntent intent, int? maxOrders = 120)
        where TIntent : class
    {
        ArgumentNullException.ThrowIfNull(intent);
        return PreviewOrders(intent, Array.Empty<object>(), maxOrders).Orders;
    }

    private (IReadOnlyList<ReplacementOrder<TIntent>> Orders, bool Complete) PreviewOrders<TIntent>(
        TIntent intent, IReadOnlyList<object> prior, int? maxOrders) where TIntent : class
    {
        var orders = new List<ReplacementOrder<TIntent>>();
        var path = new List<IReplacementEffect<TIntent>>();
        var besides = new List<string>();
        var history = new List<object>(prior);
        var used = prior.Distinct().ToList();
        var reached = new HashSet<(IReplacementEffect<TIntent>? First, string Used, object? RepeatableLast, TIntent Event)>();
        var complete = true;

        string UsedKey() => string.Join(',', history.Select(h => used.IndexOf(h)).Order())
            + "|" + string.Join('|', besides.Order(StringComparer.Ordinal));

        void Add(TIntent? result) =>
            orders.Add(new ReplacementOrder<TIntent>(path.ToList(), result) { Instead = besides.ToList() });

        void Walk(TIntent current)
        {
            if (orders.Count >= maxOrders)
            {
                complete = false;
                return;
            }
            var last = path.Count > 0 && path[^1].MayApplyMoreThanOnce ? history[^1] : null;
            if (!reached.Add((path.Count > 0 ? path[0] : null, UsedKey(), last, current))) return;
            var applicable = ApplicableNow(current, history);
            if (applicable is null)
            {
                Add(current);
                return;
            }

            if (applicable.Any(effect => effect.RequiresChoice || effect.Step == ReplacementStep.EnterAsCopy))
            {
                complete = false;
                if (path.Count > 0)
                {
                    var rider = applicable.Where(effect => effect.RequiresChoice)
                        .Select(effect => effect.Instead(current)).FirstOrDefault(text => text != null);
                    if (rider is not null) besides.Add(rider);
                    Add(current);
                    if (rider is not null) besides.RemoveAt(besides.Count - 1);
                }
                return;
            }

            foreach (var eff in applicable)
            {
                if (orders.Count >= maxOrders)
                {
                    complete = false;
                    return;
                }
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
        return (orders, complete);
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
