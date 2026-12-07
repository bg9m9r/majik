using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;

namespace Majik.Core.Services;

/// <summary>
/// Helper for routing counter placement through the
/// <see cref="ReplacementBus"/> so effects like Hardened Scales and
/// Doubling Season can rewrite the amount before it commits, AND for
/// publishing a post-commit <see cref="CounterAddedEvent"/> so
/// "Whenever one or more counters are put on …" triggers (Animation
/// Module, Conclave Mentor) can subscribe.
///
/// Callers that want their counter placement to honour replacement
/// effects should call <see cref="Add"/> instead of mutating
/// <see cref="Permanent.Counters"/> directly. When no bus is supplied
/// the placement goes through the bus the permanent's controller carries
/// (the game's, #3979); only with none at all (a bare unit test) is it a
/// direct add.
///
/// CR 614 — replacement effects observe a single "would happen" event
/// for the entire placement, regardless of count. CR 121.2 — modifiers
/// that change the count (Hardened Scales' "+1", Doubling Season's
/// "twice that many") apply during the replacement, not afterwards.
/// CR 603.6 — the post-commit trigger event carries the post-replacement
/// amount so "Whenever one or more counters are put on …" subscribers
/// see the same count Hardened Scales / Doubling Season committed.
/// </summary>
public static class CountersService
{
    /// <summary>
    /// Place <paramref name="amount"/> counters of <paramref name="type"/>
    /// on <paramref name="target"/>, routing through the supplied
    /// <see cref="ReplacementBus"/> (when non-null) so replacements can
    /// rewrite or cancel the placement before it commits. When
    /// <paramref name="eventBus"/> is supplied AND the commit landed
    /// (amount &gt; 0), a <see cref="CounterAddedEvent"/> is published
    /// so subscribers ("Whenever one or more counters are put on …"
    /// triggers) can fire.
    ///
    /// Returns the actual amount placed (which may differ from
    /// <paramref name="amount"/> after replacements fire); 0 when the
    /// placement was cancelled. <paramref name="byEffect"/> is
    /// <see cref="CounterAddIntent.ByEffect"/>: false for a cost or damage.
    /// </summary>
    public static int Add(
        Permanent target,
        CounterType type,
        int amount,
        ReplacementBus? replacements,
        IEventBus? eventBus = null,
        bool byEffect = true)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (amount <= 0) return 0;

        // #3979 — in a game the bus is never optional: a caller with none (a
        // card built without one, an effect body) routes through the bus of
        // the game the permanent is in, which its controller carries (the
        // same bus ResolvingGame reads; a simulated copy's players carry the
        // copy's). Hardened Scales, Doubling Season and Winding Constrictor
        // then see every placement (CR 614, 122.6).
        replacements ??= (target.Controller ?? target.Owner)?.Replacements;

        var intent = new CounterAddIntent(target, type, amount) { ByEffect = byEffect };

        if (replacements != null)
        {
            // CR 616.1 — the permanent's controller orders them.
            var replaced = CounterReplacementOrders.ApplyChosen(
                replacements, intent, type, intent.TargetController ?? target.Owner,
                order => CounterReplacementOrders.Describe(order, intent,
                    (amount, kind) => $"{amount} {kind} {Counters(amount)} put on {target.Name}"));
            if (replaced == null) return 0;
            intent = replaced;
        }

        if (intent.Amount <= 0) return 0;
        target.Counters.Add(intent.Type, intent.Amount);

        // CR 603.6 — publish the post-commit event so "Whenever one or
        // more counters are put on …" triggers can fire. Single event
        // per call regardless of count (CR 603.6b — a single counter-
        // placement instance, not per-counter), so Animation Module's
        // "may pay {1}" rider fires exactly once per CountersService.Add.
        eventBus?.Publish(new CounterAddedEvent(intent.Target, intent.Type, intent.Amount));

        return intent.Amount;
    }

    /// <summary>
    /// False while something says counters of this kind can't be put on
    /// <paramref name="target"/> (Solemnity, Suncleanser): a cost that puts one
    /// there can't be paid. A replacement that only lowers the number (Vizier
    /// of Remedies) leaves the cost payable.
    /// </summary>
    public static bool CanPut(Permanent target, CounterType type, ReplacementBus? replacements = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        replacements ??= (target.Controller ?? target.Owner)?.Replacements;
        var intent = new CounterAddIntent(target, type, 1) { ByEffect = false };
        return replacements?.Registered<CounterAddIntent>()
            .OfType<CounterAmountReplacement<CounterAddIntent>>()
            .Any(r => r.Change == CounterAmountChange.None && r.Applies(intent, Array.Empty<object>())) != true;
    }

    private static string Counters(int amount) => amount == 1 ? "counter is" : "counters are";
}
