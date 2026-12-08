using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 502.1 / CR 614.6 — process-level registry of per-permanent untap-skip
/// filters imposed by other game objects. Sibling of
/// <see cref="Majik.Core.Rules.CastingRestrictions"/>; same source-token
/// shape so multiple sources stack without trampling.
///
/// Three predicate flavours are supported:
/// <list type="bullet">
///   <item><b>Permanent skip</b> — "this permanent doesn't untap during its
///         controller's untap step" (Mana Vault, Stasis-style self-skip).
///         Keyed by (token, permanent); idempotent for the same pair.</item>
///   <item><b>Subtype skip</b> — "permanents with the given subtype don't
///         untap during their controllers' untap steps" (Choke for Islands;
///         later Smoke / Static Orb-adjacent global filters). Symmetric: the
///         predicate fires against any permanent with the subtype regardless
///         of who controls it or whose untap step is current.</item>
///   <item><b>Untap count cap</b> — "players can't untap more than N
///         &lt;filter&gt; during their untap steps" (Static Orb / Winter
///         Orb / Smoke). Enforced per-player by
///         <see cref="ApplyCountCaps(IReadOnlyList{Permanent}, Player)"/>:
///         out of the candidate permanents that match the cap's filter,
///         only the first <c>N</c> are allowed to untap; the rest are
///         tap-locked. Caps stack — when multiple caps apply, the result
///         is the intersection (a permanent is untap-locked if ANY cap
///         excludes it). Each cap carries an <c>IsActive</c> gate so
///         "as long as Static Orb is untapped" conditional caps re-check
///         their source's tap state at consultation time without needing
///         a tap-event surface.</item>
/// </list>
///
/// <see cref="Majik.Core.Game.TurnDriver"/>'s <c>UntapStep</c> consults
/// <see cref="ShouldSkipUntap(Permanent, Player)"/> before untapping each
/// permanent — true => skip — and then asks
/// <see cref="ApplyCountCaps(IReadOnlyList{Permanent}, Player)"/> to thin
/// the remaining candidate list by cap. Sources register on enter-the-
/// battlefield and remove on leave-the-battlefield via lifecycle binders
/// (<see cref="DoesNotUntapStaticEffect"/>, <see cref="SubtypeDoesNotUntapStaticEffect"/>,
/// <see cref="UntapCountCapStaticEffect"/>).
///
/// <para>
/// Like its sibling <see cref="Majik.Core.Rules.CastingRestrictions"/>, the
/// backing state is <b>not</b> a single process-global static. It lives in an
/// <see cref="AmbientRegistryStore{TStore}"/> scoped per-game via
/// <see cref="Majik.Core.Game.Game.EnterScope"/> (installed at game start),
/// so concurrent matches see independent untap-skip state and a finished
/// match's entries are reclaimed with its game. Outside any game scope
/// (direct-construction unit tests) the static API resolves a process-wide
/// fallback store, so the existing call sites keep working unchanged.
/// </para>
///
/// Tests that mutate the registry should call <see cref="Clear"/> in a
/// fixture/dispose path to avoid leakage across cases.
/// </summary>
public static class UntapStepRestrictions
{
    /// <summary>
    /// Per-game store: the three untap-skip rails plus the lock that guards
    /// them. One instance is minted per game scope (and one process-wide
    /// fallback backs direct-construction call sites).
    /// </summary>
    public sealed class Store
    {
        // Per-permanent skip: while at least one entry targets a permanent, it
        // does not untap. Entries keyed by source token so multiple effects can
        // stack without trampling each other.
        internal readonly List<(object Token, Permanent Target)> PermanentSkips = new();
        // Subtype skip: while at least one entry targets a subtype, every
        // permanent with that subtype is skipped regardless of controller. The
        // token guarantees per-source removability.
        internal readonly List<(object Token, CardSubtype Subtype)> SubtypeSkips = new();
        // Count caps: while at least one cap is registered, the untap step's
        // candidate list (after ShouldSkipUntap thinning) is filtered through
        // ApplyCountCaps so any cap's filter selects at most MaxCount survivors.
        // Each cap has an IsActive gate so "as long as <source> is untapped"
        // riders re-check at consultation time without a tap-event surface.
        internal readonly List<UntapCountCap> CountCaps = new();
        // Extra-untap: while at least one entry targets a permanent, that
        // permanent ALSO untaps during each OTHER player's untap step (the
        // inverse of a skip — Endbringer's "Untap this creature during each
        // other player's untap step", CR 502.1 + the printed static).
        // Keyed by source token for per-source removability.
        internal readonly List<(object Token, Permanent Target)> ExtraUntaps = new();
        internal readonly object Gate = new();
    }

    private static readonly AmbientRegistryStore<Store> _ambient = new();

    private static Store Current => _ambient.Current;

    /// <summary>
    /// Install a fresh per-game store as the ambient store for the current
    /// async flow until the returned scope is disposed. Used at game start so
    /// concurrent matches are isolated. See <see cref="Majik.Core.Game.GameRegistries"/>.
    /// </summary>
    public static IDisposable PushScope() => _ambient.Push(new Store());

    /// <summary>Install a game's own store (<see cref="Majik.Core.Game.GameRegistries"/>).</summary>
    internal static IDisposable PushScope(Store store) => _ambient.Push(store);

    /// <summary>
    /// Internal record for a count cap. <see cref="IsActive"/> is consulted
    /// at <see cref="ApplyCountCaps"/> time so the cap can gate on the
    /// source's live tap state (Static Orb / Winter Orb "as long as it is
    /// untapped" wording) without needing a TapEvent surface.
    /// </summary>
    public sealed class UntapCountCap
    {
        public object Token { get; }
        public int MaxCount { get; }
        public Func<Permanent, bool> Filter { get; }
        public Func<bool> IsActive { get; }

        public UntapCountCap(object token, int maxCount, Func<Permanent, bool> filter, Func<bool> isActive)
        {
            Token = token ?? throw new ArgumentNullException(nameof(token));
            if (maxCount < 0) throw new ArgumentOutOfRangeException(nameof(maxCount));
            MaxCount = maxCount;
            Filter = filter ?? throw new ArgumentNullException(nameof(filter));
            IsActive = isActive ?? throw new ArgumentNullException(nameof(isActive));
        }
    }

    /// <summary>
    /// Register a "<paramref name="permanent"/> doesn't untap during its
    /// controller's untap step" rider, keyed by <paramref name="token"/>.
    /// Idempotent for the same (token, permanent) pair.
    /// </summary>
    public static void MarkPermanentDoesNotUntap(object token, Permanent permanent)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(permanent);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.PermanentSkips)
            {
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Target, permanent))
                {
                    return;
                }
            }
            store.PermanentSkips.Add((token, permanent));
        }
    }

    /// <summary>
    /// Register a "permanents with <paramref name="subtype"/> don't untap
    /// during their controllers' untap steps" rider, keyed by
    /// <paramref name="token"/>. Idempotent for the same (token, subtype)
    /// pair.
    /// </summary>
    public static void MarkSubtypeDoesNotUntap(object token, CardSubtype subtype)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.SubtypeSkips)
            {
                if (ReferenceEquals(entry.Token, token) && entry.Subtype == subtype)
                {
                    return;
                }
            }
            store.SubtypeSkips.Add((token, subtype));
        }
    }

    /// <summary>
    /// Register an "untap at most <paramref name="maxCount"/> permanents
    /// matching <paramref name="filter"/> per untap step" cap (Static Orb,
    /// Winter Orb, Smoke). The <paramref name="isActive"/> gate is consulted
    /// at <see cref="ApplyCountCaps"/> time so conditional caps ("as long
    /// as it is untapped") re-check the source's live tap state without
    /// a TapEvent surface. Idempotent for the same <paramref name="token"/>
    /// — the existing registration is replaced.
    /// </summary>
    public static void MarkUntapCountCap(
        object token,
        int maxCount,
        Func<Permanent, bool> filter,
        Func<bool> isActive)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(isActive);
        var store = Current;
        lock (store.Gate)
        {
            store.CountCaps.RemoveAll(e => ReferenceEquals(e.Token, token));
            store.CountCaps.Add(new UntapCountCap(token, maxCount, filter, isActive));
        }
    }

    /// <summary>
    /// Register a "<paramref name="permanent"/> untaps during each OTHER
    /// player's untap step too" rider (CR 502.1 + the printed static —
    /// Endbringer), keyed by <paramref name="token"/>. Idempotent for the
    /// same (token, permanent) pair. The normal "controller's own untap
    /// step" untap is unaffected; this only adds the extra untap during a
    /// non-controller's untap step.
    /// </summary>
    public static void MarkUntapsDuringOtherUntapSteps(object token, Permanent permanent)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(permanent);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.ExtraUntaps)
            {
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Target, permanent))
                {
                    return;
                }
            }
            store.ExtraUntaps.Add((token, permanent));
        }
    }

    /// <summary>
    /// The permanents that should ALSO untap during
    /// <paramref name="untappingPlayer"/>'s untap step despite being
    /// controlled by another player (Endbringer's "untap this creature
    /// during each other player's untap step"). A permanent qualifies only
    /// when it is on the battlefield, currently tapped, and NOT controlled
    /// by <paramref name="untappingPlayer"/> (its controller's own untap
    /// step is handled by the normal pass). Filtering by current tap state
    /// at call time keeps the extra pass idempotent.
    /// </summary>
    public static IReadOnlyList<Permanent> ExtraUntapsDuring(Player untappingPlayer)
    {
        ArgumentNullException.ThrowIfNull(untappingPlayer);
        var store = Current;
        lock (store.Gate)
        {
            if (store.ExtraUntaps.Count == 0) return Array.Empty<Permanent>();
            var result = new List<Permanent>();
            foreach (var entry in store.ExtraUntaps)
            {
                var p = entry.Target;
                if (p.Zone != Zones.ZoneType.Battlefield) continue;
                if (!p.IsTapped) continue;
                // The permanent's OWN controller untap is the normal pass —
                // only the "each OTHER player" steps add the extra untap.
                if (ReferenceEquals(p.Controller, untappingPlayer)) continue;
                if (!result.Contains(p)) result.Add(p);
            }
            return result;
        }
    }

    /// <summary>
    /// Remove every untap-skip entry (permanent, subtype, count cap, or
    /// extra-untap) registered under <paramref name="token"/>. Used when the
    /// source permanent leaves the battlefield.
    /// </summary>
    public static void RemoveAll(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.PermanentSkips.RemoveAll(e => ReferenceEquals(e.Token, token));
            store.SubtypeSkips.RemoveAll(e => ReferenceEquals(e.Token, token));
            store.CountCaps.RemoveAll(e => ReferenceEquals(e.Token, token));
            store.ExtraUntaps.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered restriction currently prevents
    /// <paramref name="permanent"/> from untapping during
    /// <paramref name="untappingPlayer"/>'s untap step. The
    /// <paramref name="untappingPlayer"/> argument is reserved for future
    /// controller-scoped filters (e.g. "permanents you control don't
    /// untap"); v1 predicates are either self-targeted or symmetric over
    /// a subtype, so the player is informational only.
    /// </summary>
    public static bool ShouldSkipUntap(Permanent permanent, Player untappingPlayer)
    {
        if (permanent == null) return false;
        _ = untappingPlayer; // reserved for future controller-scoped filters
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.PermanentSkips)
            {
                if (ReferenceEquals(entry.Target, permanent)) return true;
            }
            foreach (var entry in store.SubtypeSkips)
            {
                if (CurrentTypes.HasSubtype(permanent, entry.Subtype)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Apply registered count caps to <paramref name="candidates"/> (the
    /// list of permanents <paramref name="untappingPlayer"/> would untap
    /// this step). For each active cap (its <c>IsActive</c> gate returns
    /// true), at most <c>MaxCount</c> candidates matching the cap's filter
    /// survive — the rest are returned in the "blocked" set. When multiple
    /// caps overlap the result is the intersection (a permanent is blocked
    /// if ANY active cap excludes it).
    ///
    /// v1 selection order: printed iteration order over <paramref name="candidates"/>.
    /// Future hook for an "untap step bot heuristic" can re-order the
    /// candidates before this call (e.g. prefer artifact-mana-source land
    /// over a basic when Winter Orb caps to 1). The cap algorithm itself
    /// is greedy first-fit and order-sensitive.
    /// </summary>
    /// <returns>
    /// Set of permanents that are blocked from untapping by at least one
    /// active count cap. Caller should skip <see cref="Permanent.Untap"/>
    /// for these.
    /// </returns>
    public static HashSet<Permanent> ApplyCountCaps(
        IReadOnlyList<Permanent> candidates,
        Player untappingPlayer)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        _ = untappingPlayer; // v1 caps are symmetric — printed wording is "players"
        var blocked = new HashSet<Permanent>();
        if (candidates.Count == 0) return blocked;

        // Snapshot active caps under lock; evaluate IsActive outside lock
        // so caller-supplied gate predicates can touch any state without
        // re-entering the registry's monitor.
        List<UntapCountCap> snapshot;
        var store = Current;
        lock (store.Gate)
        {
            if (store.CountCaps.Count == 0) return blocked;
            snapshot = new List<UntapCountCap>(store.CountCaps);
        }

        foreach (var cap in snapshot)
        {
            if (!cap.IsActive()) continue;
            var remaining = cap.MaxCount;
            foreach (var perm in candidates)
            {
                if (!cap.Filter(perm)) continue;
                if (remaining > 0)
                {
                    remaining--;
                }
                else
                {
                    // Cap quota exhausted — this permanent is blocked by
                    // THIS cap. (Other caps may have already allowed it,
                    // but caps stack as intersections.)
                    blocked.Add(perm);
                }
            }
        }

        return blocked;
    }

    /// <summary>True if any count cap is currently registered (regardless
    /// of <c>IsActive</c> state). Used by callers that want to short-circuit
    /// the cap-thinning pass when no caps exist.</summary>
    public static bool HasCountCaps
    {
        get
        {
            var store = Current;
            lock (store.Gate) return store.CountCaps.Count > 0;
        }
    }

    /// <summary>Reset the active store. Test-only.</summary>
    public static void Clear()
    {
        var store = Current;
        lock (store.Gate)
        {
            store.PermanentSkips.Clear();
            store.SubtypeSkips.Clear();
            store.CountCaps.Clear();
            store.ExtraUntaps.Clear();
        }
    }

    /// <summary>
    /// "Tap that creature. It doesn't untap during its controller's next untap
    /// step." Taps <paramref name="victim"/> (CR 701.21a; nothing happens to one
    /// already tapped) and keeps it from untapping in the next untap step of the
    /// player who controls it now (CR 502.3). The restriction lasts through that
    /// step and ends as the step after it begins (CR 611.2b): the step-started
    /// event of the untap step comes before its untap, so ending there would
    /// end the restriction before it had applied. Nothing happens to a creature
    /// that has left the battlefield.
    /// </summary>
    public static void TapAndSkipNextUntapStep(
        Permanent victim, Majik.Core.Events.IEventBus eventBus, Majik.Core.Players.Player? causedBy = null)
    {
        ArgumentNullException.ThrowIfNull(victim);
        ArgumentNullException.ThrowIfNull(eventBus);
        if (victim.Zone != Majik.Core.Zones.ZoneType.Battlefield) return;

        Majik.Core.Primitives.Fx.Tap(victim, causedBy);

        var skipToken = new object();
        MarkPermanentDoesNotUntap(skipToken, victim);

        var targetController = victim.Controller;
        var inThatUntapStep = false;
        Action<Majik.Core.Events.StepStartedEvent>? cleanup = null;
        cleanup = step =>
        {
            if (!inThatUntapStep)
            {
                inThatUntapStep = step.StepType == Majik.Core.StateMachine.StepStateType.Untap
                    && ReferenceEquals(step.Player, targetController);
                return;
            }

            // The untap step it was kept tapped through is over.
            RemoveAll(skipToken);
            if (cleanup != null) eventBus.Unsubscribe(cleanup);
        };
        eventBus.Subscribe(cleanup);
    }
}
