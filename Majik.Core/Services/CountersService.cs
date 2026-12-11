using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>
/// The counter funnel: every counter put on or removed from a permanent goes
/// through here (the raw <see cref="CounterCollection"/> mutators are banned
/// elsewhere). A placement is offered to the <see cref="ReplacementBus"/>, so
/// Hardened Scales and Doubling Season can rewrite the amount and Solemnity can
/// stop it (CR 614.1a, 614.17), then committed, then announced by a
/// <see cref="CounterAddedEvent"/> for "whenever one or more counters are put
/// on …" abilities (CR 122.6, 603.2).
///
/// CR 614 — replacement effects observe a single "would happen" event for the
/// entire placement, regardless of count; the announcement carries the amount
/// after them.
/// </summary>
public static class CountersService
{
    /// <summary>
    /// Place <paramref name="amount"/> counters of <paramref name="type"/> on
    /// <paramref name="target"/>. Returns the amount placed (which may differ
    /// after replacements); 0 when the placement was cancelled.
    /// <paramref name="byEffect"/> is <see cref="CounterAddIntent.ByEffect"/>:
    /// false for a cost or damage.
    /// <para><paramref name="putBy"/> is the player who puts the counters
    /// (CR 122.1; <see cref="CounterAddIntent.PutBy"/>), for "if you would put"
    /// and "if an opponent would put". Left out it is the controller of the
    /// spell or ability that is resolving, else the controller of the
    /// permanent: a cost it pays, a lore counter its controller adds as a
    /// turn-based action (CR 714.2b). The one that is neither passes it:
    /// infect and wither damage (CR 120.3d, 702.90c).</para>
    /// <para><paramref name="replacements"/> and <paramref name="eventBus"/>
    /// default to those of the game the permanent's controller is in, so a
    /// caller never has to hold them (#3979). Only with none at all (a bare
    /// unit test) is it a plain add.</para>
    /// </summary>
    public static int Add(
        Permanent target,
        CounterType type,
        int amount = 1,
        ReplacementBus? replacements = null,
        IEventBus? eventBus = null,
        bool byEffect = true,
        Player? putBy = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (amount <= 0) return 0;

        // The controller's bus is the one of the game the permanent is in (the
        // same ResolvingGame reads; a simulated copy's players carry the
        // copy's). Counters seeded on a card that is not on the battlefield
        // are not announced: nothing was put on a permanent, and the card may
        // be hidden.
        var player = target.Controller ?? target.Owner;
        replacements ??= player?.Replacements;
        if (target.Zone == ZoneType.Battlefield)
        {
            eventBus ??= player?.Game?.Services.EventBus ?? player?.AttachedEventBus;
        }

        putBy ??= PutBy(player, byEffect) ?? player;
        var intent = new CounterAddIntent(target, type, amount) { ByEffect = byEffect, PutBy = putBy };

        if (replacements != null)
        {
            var replaced = replacements.Apply(intent);
            if (replaced == null) return 0;
            intent = replaced;
        }

        if (intent.Amount <= 0) return 0;
        var before = target.Counters.Count(intent.Type);
        target.Counters.Add(intent.Type, intent.Amount);

        // One event per placement, however many counters (CR 603.2c), so an
        // ability that triggers on "one or more" fires once.
        eventBus?.Publish(new CounterAddedEvent(intent.Target, intent.Type, intent.Amount, before));

        return intent.Amount;
    }

    /// <summary>CR 122.1 — who puts counters now: the controller of the spell or
    /// ability resolving in the game of <paramref name="seat"/>, else null.</summary>
    internal static Player? PutBy(Player? seat, bool byEffect = true) =>
        byEffect ? seat?.Game?.Services.Stack.CurrentlyResolving?.Controller : null;

    /// <summary>
    /// Remove up to <paramref name="amount"/> counters of
    /// <paramref name="type"/> from <paramref name="target"/> (CR 122.1).
    /// Returns how many were removed.
    /// </summary>
    public static int Remove(Permanent target, CounterType type, int amount = 1)
    {
        ArgumentNullException.ThrowIfNull(target);
        var removed = Math.Min(Math.Max(amount, 0), target.Counters.Count(type));
        if (removed <= 0) return 0;
        target.Counters.Remove(type, removed);
        Announce(target, type, removed);
        return removed;
    }

    // CR 603.2c — one event per removal, however many counters.
    private static void Announce(Permanent target, CounterType type, int removed)
    {
        if (target.Zone != ZoneType.Battlefield) return;
        var player = target.Controller ?? target.Owner;
        (player?.Game?.Services.EventBus ?? player?.AttachedEventBus)
            ?.Publish(new CountersRemovedEvent(target, type, removed, target.Counters.Count(type)));
    }

    /// <summary>Remove every counter of <paramref name="type"/> from
    /// <paramref name="target"/>. Returns how many there were.</summary>
    public static int RemoveAll(Permanent target, CounterType type)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Remove(target, type, target.Counters.Count(type));
    }

    /// <summary>Remove every counter of every kind from
    /// <paramref name="target"/> ("remove all counters"). Returns how many
    /// there were.</summary>
    public static int RemoveAll(Permanent target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var kinds = target.Counters.All.Where(c => c.Value > 0).ToList();
        var removed = target.Counters.Clear();
        foreach (var (kind, count) in kinds) Announce(target, kind, count);
        return removed;
    }

    /// <summary>Counters on a suspended card (CR 702.62a). A card in exile is
    /// not a permanent, so no counter replacement and no "counters are put on a
    /// permanent" ability covers them.</summary>
    internal static void AddToExiledCard(CounterCollection counters, CounterType type, int amount) =>
        counters.Add(type, amount);

    /// <summary>The removal counterpart of <see cref="AddToExiledCard"/>.</summary>
    internal static void RemoveFromExiledCard(CounterCollection counters, CounterType type, int amount) =>
        counters.Remove(type, amount);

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
            .Any(r => r.IsProhibition && r.Applies(intent, Array.Empty<object>())) != true;
    }
}
