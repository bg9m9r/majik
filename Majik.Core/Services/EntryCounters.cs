using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.Sagas;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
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
/// result, the controller of the entering permanent chooses the order
/// (<see cref="ReplacementBus.Choices{TIntent}"/>;
/// <see cref="Players.Agents.IPlayerAgent.ChooseReplacementOrderAsync"/>).
/// </para>
/// </summary>
public static class EntryCounters
{
    /// <summary>
    /// The entry counters of <paramref name="intent"/> after the
    /// counter-placement replacements, in the order their controller chooses
    /// (CR 616.1). Unchanged when the card is not entering the
    /// battlefield as a permanent, carries no counters, or was already
    /// resolved.
    /// </summary>
    public static ZoneMoveIntent Resolve(ZoneMoveIntent intent, ReplacementBus? bus)
    {
        if (!Pending(intent, out var permanent)) return intent;
        var controller = EnteringController(intent, permanent);
        bus ??= controller?.Replacements;
        var placed = new List<(CounterType Type, int Amount)>();
        var lore = IntrinsicLore(intent, permanent);
        if (lore > 0 && ReadAhead.FinalChapter(intent, permanent, controller) > 0)
        {
            CopyGifts.AbandonEntry(permanent);
            throw new UnsupportedGameActionException($"Read ahead on {permanent.Name} requires an awaited battlefield entry (#4801).");
        }
        foreach (var (type, amount) in Requested(WithIntrinsic(intent, permanent, lore)))
        {
            var add = Intent(permanent, type, amount, controller);
            if (bus == null) { placed.Add((type, amount)); continue; }
            Keep(placed, bus.Apply(add));
        }
        return Resolved(intent, placed);
    }

    /// <summary>
    /// <see cref="Resolve"/> on a path holding a <see cref="ResolutionContext"/>:
    /// the controller is asked through it, without blocking.
    /// </summary>
    public static async ValueTask<ZoneMoveIntent> ResolveAsync(
        ZoneMoveIntent intent, ReplacementBus? bus, ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!Pending(intent, out var permanent)) return intent;
        var controller = EnteringController(intent, permanent);
        bus ??= controller?.Replacements;
        var placed = new List<(CounterType Type, int Amount)>();
        var lore = IntrinsicLore(intent, permanent);
        if (lore > 0 && controller is not null && ReadAhead.FinalChapter(intent, permanent, controller) is > 0 and var final)
            lore = await ReadAhead.ChooseAsync(permanent, final, controller, ctx).ConfigureAwait(false);
        foreach (var (type, amount) in Requested(WithIntrinsic(intent, permanent, lore)))
        {
            var add = Intent(permanent, type, amount, controller);
            if (bus == null) { placed.Add((type, amount)); continue; }
            Keep(placed, await bus.ApplyAsync(add, ctx).ConfigureAwait(false));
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
            || IntrinsicLoyalty(intent, permanent) > 0 || IntrinsicLore(intent, permanent) > 0
            || IntrinsicDefense(intent, permanent) > 0;
    }

    /// <summary>CR 306.5b — the loyalty counters the permanent's own printed
    /// loyalty gives it as it enters.</summary>
    private static int IntrinsicLoyalty(ZoneMoveIntent intent, Permanent permanent) =>
        intent.FromZone == ZoneType.Battlefield ? 0 : permanent.PrintedLoyalty ?? 0;

    // CR 714.3a. Consult the face that is entering, after zone replacements.
    private static int IntrinsicLore(ZoneMoveIntent intent, Permanent permanent)
    {
        if (intent.FromZone == ZoneType.Battlefield || permanent.IsFaceDown) return 0;
        if (EnteringCopy(permanent)?.ActiveValues?.Spec.Values is { } values)
            return values.Subtypes.Contains(CardSubtype.Saga) ? 1 : 0;
        return (intent.EnteringFaceOrdinal != permanent.UpFaceOrdinal && permanent.PrintedDefinition is { } print
            ? print.Faces[intent.EnteringFaceOrdinal].Printed.Subtypes.Contains(CardSubtype.Saga)
            : CurrentTypes.HasSubtype(permanent, CardSubtype.Saga)) ? 1 : 0;
    }

    // CR 310.4b. Read the selected face and any copy replacement before entry.
    private static int IntrinsicDefense(ZoneMoveIntent intent, Permanent permanent)
    {
        if (intent.FromZone == ZoneType.Battlefield || permanent.IsFaceDown) return 0;
        if (EnteringCopy(permanent)?.ActiveValues?.Spec is { } copy)
            return copy.Values.Types.Contains(CardType.Battle) ? copy.PrintedDefense ?? 0 : 0;
        if (permanent.PrintedDefinition is { } print)
            return print.Faces[intent.EnteringFaceOrdinal].Printed.Defense ?? 0;
        return permanent is Battle battle ? battle.StartingDefense : 0;
    }

    internal static CopyGifts? EnteringCopy(Permanent permanent) => permanent.ActiveEffects is { } effects
        ? CopyGifts.Latest(effects, permanent, asEntering: true)?.Copy : null;

    private static ZoneMoveIntent WithIntrinsic(ZoneMoveIntent intent, Permanent permanent, int lore) =>
        intent.WithExtraCounter(CounterType.Loyalty, IntrinsicLoyalty(intent, permanent))
            .WithExtraCounter(CounterType.Lore, lore)
            .WithExtraCounter(CounterType.Defense, IntrinsicDefense(intent, permanent));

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
        var setup = new ZoneMoveIntent(permanent, ZoneType.Library, ZoneType.Battlefield);
        if (IntrinsicDefense(setup, permanent) is > 0 and var defense && permanent.Counters.Count(CounterType.Defense) == 0)
            permanent.Counters.Add(CounterType.Defense, defense);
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
        // CR 122.6 — the player it enters under puts the counters it enters with.
        new(permanent, type, amount) { EnteringController = controller ?? permanent.Owner, PutBy = controller ?? permanent.Owner };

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
}
