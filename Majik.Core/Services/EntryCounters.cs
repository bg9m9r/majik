using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>
/// #4425 — the counters a permanent enters the battlefield with.
///
/// <para>
/// CR 122.6: counters "put" on an object include those it is given as it
/// enters the battlefield, so the counter-placement replacements (Doubling
/// Season, Hardened Scales, Winding Constrictor, Innkeeper's Talent, …) apply
/// to them (CR 614.12). The "enters with N counters" replacements accumulate
/// the amounts on the <see cref="ZoneMoveIntent"/>
/// (<see cref="ZoneMoveIntent.PlusOneCountersOnEnter"/>,
/// <see cref="ZoneMoveIntent.CountersOnEnter"/>); here each counter kind is
/// offered, as one <see cref="CounterAddIntent"/> carrying the controller the
/// permanent enters under, to every counter-placement replacement, and the
/// results are what <see cref="Place"/> puts on the permanent. This is the
/// one place entry counters are put on a permanent.
/// </para>
/// <para>
/// #4429 — they were "put" on it (CR 122.6), so the zone service publishes a
/// <see cref="Events.CounterAddedEvent"/> for each kind, as
/// <see cref="CountersService.Add"/> does, once the permanent is on the
/// battlefield and its move is announced (CR 603.2, 603.6a: its own abilities
/// see them).
/// </para>
/// <para>
/// #4427 — CR 306.5b: a planeswalker's intrinsic "enters with loyalty counters
/// equal to its printed loyalty" is added here, to whatever else it enters
/// with, so every path onto the battlefield gives it and the replacements see
/// it.
/// </para>
/// <para>
/// CR 616.1: when two or more replacements apply and the order changes the
/// result, the controller of the entering permanent chooses the order. On a
/// path holding a <see cref="ResolutionContext"/> (<see cref="ResolveAsync"/>)
/// their agent is asked (<see cref="Players.Agents.IPlayerAgent.ChooseReplacementOrderAsync"/>);
/// elsewhere, and for a bot, the order best for that player is taken:
/// the most counters, or the fewest -1/-1 counters.
/// </para>
/// </summary>
public static class EntryCounters
{
    /// <summary>Kinds of counters a permanent's controller wants fewer of.</summary>
    private static bool Unwanted(CounterType type) =>
        type == CounterType.MinusOneMinusOne || type == CounterType.MinusZeroMinusOne;

    /// <summary>
    /// The entry counters of <paramref name="intent"/> after the
    /// counter-placement replacements, the order chosen by default
    /// (no player is asked). Unchanged when the card is not entering the
    /// battlefield as a permanent, carries no counters, or was already
    /// resolved.
    /// </summary>
    public static ZoneMoveIntent Resolve(ZoneMoveIntent intent, ReplacementBus? bus)
    {
        if (!Pending(intent, out var permanent)) return intent;
        var controller = EnteringController(intent, permanent);
        bus ??= controller?.Replacements;
        var placed = new List<(CounterType Type, int Amount)>();
        foreach (var (type, amount) in Requested(WithIntrinsic(intent, permanent)))
        {
            var add = Intent(permanent, type, amount, controller);
            if (bus == null) { placed.Add((type, amount)); continue; }
            var options = Options(bus, add, controller);
            Keep(placed, bus.ApplyInOrder(add, options[0].Order));
        }
        return Resolved(intent, placed);
    }

    /// <summary>
    /// <see cref="Resolve"/> on a path that can ask a player: when the order
    /// of two or more replacements changes the result, the entering
    /// permanent's controller chooses it (CR 616.1).
    /// </summary>
    public static async ValueTask<ZoneMoveIntent> ResolveAsync(
        ZoneMoveIntent intent, ReplacementBus? bus, ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!Pending(intent, out var permanent)) return intent;
        var controller = EnteringController(intent, permanent);
        bus ??= controller?.Replacements;
        var placed = new List<(CounterType Type, int Amount)>();
        foreach (var (type, amount) in Requested(WithIntrinsic(intent, permanent)))
        {
            var add = Intent(permanent, type, amount, controller);
            if (bus == null) { placed.Add((type, amount)); continue; }
            var options = Options(bus, add, controller);
            var pick = 0;
            if (options.Count > 1 && controller != null && ctx.Game != null
                && ctx.AgentFor(controller) is { } agent)
            {
                var labels = options.Select(o => o.Label).ToList();
                pick = await agent.ChooseReplacementOrderAsync(ctx.Game, labels, ctx.Ct).ConfigureAwait(false);
                if (pick < 0 || pick >= options.Count) pick = 0;
            }
            Keep(placed, bus.ApplyInOrder(add, options[pick].Order));
        }
        return Resolved(intent, placed);
    }

    /// <summary>
    /// Put the entry counters on <paramref name="permanent"/> as it lands
    /// (CR 614.1c-d: it enters with them). Resolves them first if no earlier
    /// step did. Called only by <see cref="ZoneService"/>'s commit, which
    /// announces what is returned: one entry per kind of counter put on it.
    /// </summary>
    internal static IReadOnlyList<(CounterType Type, int Amount)> Place(
        Permanent permanent, ZoneMoveIntent intent, ReplacementBus? bus)
    {
        var placed = Requested(Resolve(intent, bus)).ToList();
        foreach (var (type, amount) in placed)
        {
            permanent.Counters.Add(type, amount);
        }
        return placed;
    }

    private static bool Pending(ZoneMoveIntent intent, out Permanent permanent)
    {
        permanent = null!;
        if (intent.EntryCountersReplaced || intent.ToZone != ZoneType.Battlefield) return false;
        if (intent.Card is not Permanent p) return false;
        permanent = p;
        return intent.PlusOneCountersOnEnter > 0 || intent.CountersOnEnter.Values.Any(n => n > 0)
            || IntrinsicLoyalty(intent, permanent) > 0;
    }

    /// <summary>CR 306.5b — the loyalty counters the permanent's own printed
    /// loyalty gives it as it enters.</summary>
    private static int IntrinsicLoyalty(ZoneMoveIntent intent, Permanent permanent) =>
        intent.FromZone == ZoneType.Battlefield ? 0 : permanent.PrintedLoyalty ?? 0;

    private static ZoneMoveIntent WithIntrinsic(ZoneMoveIntent intent, Permanent permanent) =>
        intent.WithExtraCounter(CounterType.Loyalty, IntrinsicLoyalty(intent, permanent));

    /// <summary>
    /// A permanent put on a battlefield that is being set up, not moved onto it
    /// (a board built by hand outside a game, a test's starting position): it
    /// has its printed loyalty (CR 306.5b). There is no entry, so nothing is
    /// replaced.
    /// </summary>
    internal static void PlaceOnSetUpBoard(Permanent permanent)
    {
        if (permanent.PrintedLoyalty is { } loyalty && permanent.Counters.Count(CounterType.Loyalty) == 0)
            permanent.Counters.Add(CounterType.Loyalty, loyalty);
    }

    private static Player? EnteringController(ZoneMoveIntent intent, Permanent permanent) =>
        intent.Controller ?? permanent.Controller ?? permanent.Owner;

    /// <summary>Each kind of counter the permanent would enter with, +1/+1
    /// first; +1/+1 counters from both channels are one placement.</summary>
    private static IEnumerable<(CounterType Type, int Amount)> Requested(ZoneMoveIntent intent)
    {
        var plusOne = intent.PlusOneCountersOnEnter
            + (intent.CountersOnEnter.TryGetValue(CounterType.PlusOnePlusOne, out var n) ? n : 0);
        if (plusOne > 0) yield return (CounterType.PlusOnePlusOne, plusOne);
        foreach (var (type, amount) in intent.CountersOnEnter.OrderBy(kv => kv.Key.Name, StringComparer.Ordinal))
        {
            if (type == CounterType.PlusOnePlusOne || amount <= 0) continue;
            yield return (type, amount);
        }
    }

    private static CounterAddIntent Intent(Permanent permanent, CounterType type, int amount, Player? controller) =>
        new(permanent, type, amount) { EnteringController = controller ?? permanent.Owner };

    private static void Keep(List<(CounterType Type, int Amount)> placed, CounterAddIntent? result)
    {
        if (result is { Amount: > 0 }) placed.Add((result.Type, result.Amount));
    }

    private static ZoneMoveIntent Resolved(ZoneMoveIntent intent, List<(CounterType Type, int Amount)> placed)
    {
        var plusOne = 0;
        var bag = ImmutableDictionary<CounterType, int>.Empty;
        foreach (var (type, amount) in placed)
        {
            if (type == CounterType.PlusOnePlusOne) plusOne += amount;
            else bag = bag.SetItem(type, (bag.TryGetValue(type, out var have) ? have : 0) + amount);
        }
        return intent with
        {
            PlusOneCountersOnEnter = plusOne,
            CountersOnEnter = bag,
            EntryCountersReplaced = true,
        };
    }

    /// <summary>One choosable order, described for the player.</summary>
    internal sealed record Option(IReadOnlyList<IReplacementEffect<CounterAddIntent>> Order, int Result, string Label);

    /// <summary>
    /// CR 616.1 — the orders the controller can choose between, one per
    /// distinct result, best for <paramref name="controller"/> first. A single
    /// entry when the order does not matter.
    /// </summary>
    internal static IReadOnlyList<Option> Options(ReplacementBus bus, CounterAddIntent add, Player? controller)
    {
        var orders = bus.Orders(add);
        var unwanted = Unwanted(add.Type);
        var distinct = orders
            .GroupBy(o => o.Result?.Amount ?? 0)
            .Select(g => g.First())
            .OrderBy(o => unwanted ? (o.Result?.Amount ?? 0) : -(o.Result?.Amount ?? 0))
            .ToList();
        if (distinct.Count == 0) return [new Option(Array.Empty<IReplacementEffect<CounterAddIntent>>(), add.Amount, "")];
        return distinct
            .Select(o => new Option(o.Effects, o.Result?.Amount ?? 0, Describe(add, o)))
            .ToList();
    }

    private static string Describe(CounterAddIntent add, ReplacementOrder<CounterAddIntent> order)
    {
        var names = string.Join(", then ", order.Effects.Select(SourceName));
        var amount = order.Result?.Amount ?? 0;
        var type = (order.Result ?? add).Type.Name;
        return $"{names}: {add.Target.Name} enters with {amount} {type} counter{(amount == 1 ? "" : "s")}";
    }

    private static string SourceName(object effect) => effect switch
    {
        IReplacementSource { Source: { } source } => source.Name,
        IReplacementEffect<CounterAddIntent> { Tag: ICard tagged } => tagged.Name,
        _ => effect.GetType().Name,
    };
}
