using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Simulation;

/// <summary>
/// #4148: gives a simulated copy of a game its OWN abilities, costs, effects
/// and the closures inside them, bound to the copy's cards and players.
///
/// <para>A card's abilities are built once, from its factory or its printed
/// text, as objects and closures that hold the card they belong to, its
/// controller, other cards (a land, an imprinted card) and their own runtime
/// state ("activated this turn", a chosen colour). A copy that shared those
/// objects with the live card would act on the live game: Sunbaked Canyon's
/// "{T}, Pay 1 life" tapped the live Canyon and took life from the live
/// player. Rebuilding the card from its factory is not an option: it would
/// lose the state the closures hold (Cavern of Souls' chosen type) and the
/// abilities granted during the game.</para>
///
/// <para>So the behaviour graph is copied: every object reachable from a
/// copied card's behaviour (abilities, cost and effect objects, delegates and
/// the compiler-generated closure classes behind them, collections, arrays)
/// is copied once per simulated game; every <see cref="Card"/> reached is
/// replaced by the copy's card with the same <see cref="Card.InstanceId"/>,
/// every <see cref="Player"/> by the copy's player. Shared, never copied:
/// immutable leaf values (<see cref="Classify"/>) and the game's services
/// (event bus, zones, buses, managers), which effects already resolve through
/// the game they run in (<c>ResolvingGame</c>, #3984/#4001).</para>
///
/// <para>One instance per clone: its memo keeps the copy's internal sharing
/// (two abilities closing over one "chosen colour" holder still share one
/// holder in the copy) and ends cycles.</para>
/// </summary>
internal sealed class SimRebinder
{
    private readonly IReadOnlyDictionary<Guid, ICard> _cards;
    private readonly IReadOnlyDictionary<Player, Player> _players;
    private readonly SimServices? _services;
    private readonly Dictionary<object, object> _memo = new(ReferenceEqualityComparer.Instance);

    /// <summary>Objects that stand for others in the copy (a copy effect's own game for the template's); null for a simulated game.</summary>
    private readonly IReadOnlyDictionary<object, object>? _substitutes;

    /// <summary>A card the map does not name stays the object it is, instead of being copied as a card of no zone (a copy effect's rebind, never a simulated game's).</summary>
    private readonly bool _keepsOtherCards;

    /// <summary>
    /// Every zone and zone manager of the live players and of the copy's own
    /// players, to the copy's: a card's zone pointer (<c>HeldBy</c>), set by
    /// the cloner to the copy's zone, stays that zone; a closure that captured
    /// a live player's zone gets the copy player's zone of the same type.
    /// </summary>
    private readonly Dictionary<object, object> _zones = new(ReferenceEqualityComparer.Instance);

    private static readonly Majik.Core.Zones.ZoneType[] ZoneTypes =
    [
        Majik.Core.Zones.ZoneType.Library, Majik.Core.Zones.ZoneType.Hand, Majik.Core.Zones.ZoneType.Battlefield,
        Majik.Core.Zones.ZoneType.Graveyard, Majik.Core.Zones.ZoneType.Exile, Majik.Core.Zones.ZoneType.Stack,
        Majik.Core.Zones.ZoneType.Command, Majik.Core.Zones.ZoneType.Sideboard,
    ];

    /// <param name="services">The copy's own services, which every service the
    /// copy's behaviour reaches becomes. Null (a frozen snapshot that is never
    /// run, only copied again): services are left as they are, and the copy
    /// that runs maps them.</param>
    internal SimRebinder(IReadOnlyDictionary<Guid, ICard> cards, IReadOnlyDictionary<Player, Player> players,
        SimServices? services = null, IReadOnlyDictionary<object, object>? substitutes = null, bool keepsOtherCards = false)
    {
        _substitutes = substitutes;
        _keepsOtherCards = keepsOtherCards;
        _cards = cards;
        _players = players;
        _services = services;
        foreach (var (live, copy) in players)
        {
            _zones[live.Zones] = copy.Zones;
            _zones[copy.Zones] = copy.Zones;
            foreach (var t in ZoneTypes)
            {
                var copyZone = copy.Zones.GetZone(t);
                _zones[live.Zones.GetZone(t)] = copyZone;
                _zones[copyZone] = copyZone;
            }
        }
    }

    /// <summary>CR 707.2 — map references in a printed ability to its new bearer
    /// and controller. Other cards and game services still belong to this game.</summary>
    internal static SimRebinder ForCopiedAbility(object source, object target, Player from, Player to,
        SimServices? services = null)
    {
        var substitutes = new Dictionary<object, object>(ReferenceEqualityComparer.Instance) { [source] = target };
        if (from.Game is { } oldGame && to.Game is { } game)
        {
            substitutes[oldGame] = game;
            substitutes[oldGame.Services.Players] = game.Services.Players;
        }
        return new SimRebinder(new Dictionary<Guid, ICard>(), new Dictionary<Player, Player> { [from] = to },
            services, substitutes, keepsOtherCards: true);
    }

    // A factory closure typed on another kind of permanent can fail halfway
    // through its graph (#5432). Never expose its unfinished objects to a
    // sibling ability or registration in this same binding.
    internal T? TryCopy<T>(T printed, bool allowRebuild) where T : class
    {
        if (!allowRebuild) return (T)Rebind(printed)!;
        var before = _memo.Keys.ToHashSet(ReferenceEqualityComparer.Instance);
        try { return (T)Rebind(printed)!; }
        catch (InvalidCastException)
        {
            foreach (var key in _memo.Keys.Where(key => !before.Contains(key)).ToArray())
                _memo.Remove(key);
            return null;
        }
    }

    /// <summary>How the copy treats an object of a type. Every type falls in
    /// exactly one kind; <see cref="Unknown"/> is shared but fails the guard
    /// (SimulatedGamesShareNothingWithTheLiveGameTests), so a new kind of
    /// object is never shared silently.</summary>
    internal enum Kind
    {
        /// <summary>An immutable value (<see cref="IsLeaf"/>): shared.</summary>
        Leaf,
        /// <summary>A card: replaced by the copy's card with the same id.</summary>
        Card,
        /// <summary>A player: replaced by the copy's player.</summary>
        Player,
        /// <summary>A player's zone or zone manager: replaced by the copy player's, never duplicated.</summary>
        Zone,
        /// <summary>A game service (<see cref="SimServices"/>): replaced by the copy's own.</summary>
        Service,
        /// <summary>A delegate: re-created over a copy of its target.</summary>
        Delegate,
        /// <summary>An array: copied element by element.</summary>
        Array,
        /// <summary>A hashed collection (Dictionary, HashSet): rebuilt, since keys change identity.</summary>
        Hashed,
        /// <summary>Behaviour state (any other Majik type, plain collections, tuples, boxes): copied field by field.</summary>
        Copy,
        /// <summary>Not classified: shared, and the guard fails until it is classified.</summary>
        Unknown,
    }

    private static readonly ConcurrentDictionary<Type, Kind> KindCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> FieldCache = new();

    /// <summary>
    /// Immutable types shared by every copy: value objects, card data, the
    /// card repository, reflection and text-matching objects, comparers.
    /// </summary>
    private static readonly Type[] LeafBases =
    [
        typeof(Majik.Core.CardData.ICardRepository),
        typeof(Majik.Core.ValueObjects.ManaCost),
        typeof(MemberInfo),
        typeof(Module),
        typeof(Assembly),
        typeof(System.Text.RegularExpressions.Regex),
        typeof(StringComparer),
        typeof(System.Globalization.CultureInfo),
        // A card's legality per format (CardEntity.Legalities), shared by the pool.
        typeof(System.Collections.Frozen.FrozenDictionary<string, string>),
    ];

    /// <summary>The treatment of <paramref name="t"/> (cached).</summary>
    internal static Kind Classify(Type t) => KindCache.GetOrAdd(t, ClassifyUncached);

    /// <summary>Immutable: shared by every copy.</summary>
    internal static bool IsLeaf(Type t) => Classify(t) == Kind.Leaf;

    private static Kind ClassifyUncached(Type t)
    {
        if (t.IsPrimitive || t.IsEnum || t.IsPointer || t == typeof(string) || t == typeof(decimal)
            || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan) || t == typeof(Guid))
            return Kind.Leaf;
        // A card definition (L5): immutable data shared by every game and every copy of one.
        if (typeof(Majik.Core.Definitions.IDefinitionData).IsAssignableFrom(t)) return Kind.Leaf;
        if (typeof(Card).IsAssignableFrom(t)) return Kind.Card;
        if (typeof(Player).IsAssignableFrom(t)) return Kind.Player;
        if (typeof(Majik.Core.Zones.IZone).IsAssignableFrom(t) || typeof(Majik.Core.Zones.ZoneManager).IsAssignableFrom(t)) return Kind.Zone;
        if (typeof(Delegate).IsAssignableFrom(t)) return Kind.Delegate;
        if (t.IsArray) return Kind.Array;
        if (SimServices.Maps(t)) return Kind.Service;
        foreach (var b in LeafBases)
            if (b.IsAssignableFrom(t)) return Kind.Leaf;
        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            if (def == typeof(Dictionary<,>) || def == typeof(HashSet<>)) return Kind.Hashed;
            if (def == typeof(EqualityComparer<>) || def == typeof(Comparer<>)) return Kind.Leaf;
            // An immutable set of values (a definition's colours or types) holds nothing of a game.
            if (def == typeof(System.Collections.Immutable.ImmutableHashSet<>)
                && !MayHoldReference(t.GetGenericArguments()[0])) return Kind.Leaf;
        }
        // A struct with no field that can hold a reference needs no work; a
        // class with no instance field at all (a stateless strategy, the
        // compiler's cache of capture-free lambdas) has nothing to copy.
        if (t.IsValueType && Fields(t).Length == 0) return Kind.Leaf;
        if (!t.IsValueType && t != typeof(object) && !HasInstanceFields(t)) return Kind.Leaf;

        var ns = t.Namespace ?? "";
        if (ns.StartsWith("Majik.", StringComparison.Ordinal) || t.Assembly == typeof(SimRebinder).Assembly)
            return IsDeeplyImmutable(t) ? Kind.Leaf : Kind.Copy;
        if (t == typeof(object)) return Kind.Copy; // a lock object
        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            if (def == typeof(List<>) || def == typeof(KeyValuePair<,>) || def == typeof(Queue<>)
                || def == typeof(Stack<>) || def == typeof(LinkedList<>) || def == typeof(LinkedListNode<>)
                || def == typeof(SortedSet<>) || def == typeof(Nullable<>) || def == typeof(StrongBox<>)
                || def == typeof(System.Collections.ObjectModel.ReadOnlyCollection<>)
                || def == typeof(System.Collections.Immutable.ImmutableArray<>))
                return Kind.Copy;
            var name = t.Name;
            if (ns == "System" && (name.StartsWith("Tuple`", StringComparison.Ordinal) || name.StartsWith("ValueTuple`", StringComparison.Ordinal)))
                return Kind.Copy;
        }
        return Kind.Unknown;
    }

    /// <summary>The instance fields of <paramref name="t"/> (all base classes) that can hold something to rebind.</summary>
    internal static FieldInfo[] Fields(Type t) => FieldCache.GetOrAdd(t, static type =>
    {
        var list = new List<FieldInfo>();
        for (var c = type; c != null && c != typeof(object); c = c.BaseType)
            foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (MayHoldReference(f.FieldType)) list.Add(f);
        return list.ToArray();
    });

    [ThreadStatic] private static HashSet<Type>? _judging;

    /// <summary>
    /// A type whose every instance field (at every level) is readonly and of a
    /// type that is itself a leaf, with no room for a subclass to differ (a
    /// sealed type or a struct): nothing reachable from it can change or be a
    /// card, a player or a service, so every copy can share it. Definition
    /// records (a printed kicker cost, a split half's characteristics) are
    /// such types. A type that refers to itself is not judged immutable.
    /// </summary>
    internal static bool IsDeeplyImmutable(Type t)
    {
        _judging ??= new HashSet<Type>();
        if (!_judging.Add(t)) return false;
        try
        {
            for (var c = t; c != null && c != typeof(object) && c != typeof(ValueType); c = c.BaseType)
                foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!f.IsInitOnly) return false;
                    var ft = f.FieldType;
                    if (!MayHoldReference(ft)) continue;
                    if (!ft.IsValueType && !ft.IsSealed) return false;
                    if (Classify(ft) != Kind.Leaf) return false;
                }
            return true;
        }
        finally { _judging.Remove(t); }
    }

    private static bool HasInstanceFields(Type t)
    {
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            if (c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Length > 0)
                return true;
        return false;
    }

    private static bool MayHoldReference(Type t)
    {
        if (t.IsPrimitive || t.IsEnum || t.IsPointer || t == typeof(string) || t == typeof(decimal)
            || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan) || t == typeof(Guid))
            return false;
        if (!t.IsValueType) return true;
        if (Nullable.GetUnderlyingType(t) is { } u) return MayHoldReference(u);
        // A struct: does any of its fields hold a reference?
        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            if (f.FieldType != t && MayHoldReference(f.FieldType)) return true;
        return false;
    }

    /// <summary>
    /// The copy's version of <paramref name="o"/>: the copy's card or player,
    /// the shared object itself, or a copy of it bound to the copy.
    /// </summary>
    internal object? Rebind(object? o)
    {
        if (o is null) return null;
        if (_substitutes is not null && _substitutes.TryGetValue(o, out var substitute)) return substitute;
        var t = o.GetType();
        var kind = Classify(t);
        switch (kind)
        {
            case Kind.Leaf:
            case Kind.Unknown:
                return o;
            case Kind.Service:
                return _services?.Map(o) ?? o;
            case Kind.Card:
                return _cards.TryGetValue(((Card)o).InstanceId, out var cc) ? cc : _keepsOtherCards ? o : CopyOfACardInNoZone((Card)o);
            case Kind.Player:
                return _players.TryGetValue((Player)o, out var cp) ? cp : o;
            case Kind.Zone:
                // A zone of no player in this game is left as it is; the guard fails on it.
                return _zones.TryGetValue(o, out var cz) ? cz : o;
        }

        if (_memo.TryGetValue(o, out var done)) return done;

        switch (kind)
        {
            case Kind.Delegate:
                return RebindDelegate((Delegate)o);
            case Kind.Array:
                return RebindArray((Array)o);
            case Kind.Hashed:
                return RebindHashed(o, t);
        }

        var copy = MemberwiseCloneOf(o);
        if (t.IsValueType)
        {
            // A boxed struct (rare): a box has no identity to keep; reflection.
            foreach (var f in Fields(t))
            {
                var v = f.GetValue(o);
                if (v is not null) f.SetValue(copy, Rebind(v));
            }
            return copy;
        }
        _memo[o] = copy;
        FixupPlans.GetOrAdd(t, BuildFixup)(copy, this);
        foreach (var carry in SimSideTables.For(t)) carry(o, copy, this);
        return copy;
    }

    // #4757 — the copy's own object for each card of the copied game that is
    // in no zone, and those objects themselves.
    private readonly Dictionary<Card, Card> _inNoZone = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Card> _madeHere = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The copy's own object for a card the copied game still refers to but
    /// holds in no zone: a face-down permanent that has left the battlefield
    /// (its last known information is of it, CR 708.9, not of the card it
    /// represented), a token that has ceased to exist (CR 111.7), a card a
    /// closure keeps as a pattern. The copy never holds the live object: what
    /// it does to its own is its own. One per live object, made when first
    /// reached, relinked and bound like every copied card.
    /// </summary>
    internal Card CopyOfACardInNoZone(Card live)
    {
        if (_madeHere.Contains(live)) return live;
        if (_inNoZone.TryGetValue(live, out var made)) return made;
        live.MaterializeBehaviour();
        var copy = live.CloneForSim();
        _inNoZone[live] = copy;
        _madeHere.Add(copy);
        copy.RelinkReferences(live, _cards, _players);
        copy.CarryCastingRestrictionsFrom(live);
        copy.RebindBehaviour(this);
        return copy;
    }

    /// <summary>
    /// Give <paramref name="made"/>, an object made for the copy by hand (a
    /// continuous effect's <c>CloneForSim</c>), its own of everything it still
    /// holds of the copied game: the closures, lists and arrays its maker
    /// handed over from the live object become copies bound to the copy. A later reference to
    /// <paramref name="original"/> (such as a registration’s undo) resolves to this same object.
    /// </summary>
    internal void RebindInPlace(object original, object made)
    {
        _memo[original] = made;
        _memo[made] = made;
        // The same per-type plan that binds a copy Rebind makes itself.
        FixupPlans.GetOrAdd(made.GetType(), BuildFixup)(made, this);
    }

    /// <summary>The copy's card for <paramref name="live"/>: the copied card
    /// with its id, or the copy's own object for one in no zone.</summary>
    internal Card CopyOf(Card live) => (Card)Rebind(live)!;

    private static readonly ConcurrentDictionary<Type, Action<object, SimRebinder>> FixupPlans = new();

    /// <summary>
    /// The per-type copy plan, compiled once: for every field of a class that
    /// can hold a reference, <c>copy.f = (T)rebinder.Rebind(copy.f)</c> (the
    /// copy starts as a memberwise clone of the original). A field of a struct
    /// type that holds references goes through reflection.
    /// </summary>
    private static Action<object, SimRebinder> BuildFixup(Type t)
    {
        var fields = Fields(t);
        var classFields = fields.Where(f => !f.FieldType.IsValueType).ToArray();
        var structFields = fields.Where(f => f.FieldType.IsValueType).ToArray();
        var rebind = typeof(SimRebinder).GetMethod(nameof(Rebind), BindingFlags.Instance | BindingFlags.NonPublic)!;
        var dm = new System.Reflection.Emit.DynamicMethod($"Fixup_{t.Name}", null, [typeof(object), typeof(SimRebinder)],
            typeof(SimRebinder).Module, skipVisibility: true);
        var il = dm.GetILGenerator();
        foreach (var f in classFields)
        {
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Castclass, t);
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Castclass, t);
            il.Emit(System.Reflection.Emit.OpCodes.Ldfld, f);
            il.Emit(System.Reflection.Emit.OpCodes.Call, rebind);
            il.Emit(System.Reflection.Emit.OpCodes.Castclass, f.FieldType);
            il.Emit(System.Reflection.Emit.OpCodes.Stfld, f);
        }
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        var compiled = (Action<object, SimRebinder>)dm.CreateDelegate(typeof(Action<object, SimRebinder>));
        if (structFields.Length == 0) return compiled;
        return (copy, r) =>
        {
            compiled(copy, r);
            foreach (var f in structFields)
            {
                var v = f.GetValue(copy);
                if (v is not null) f.SetValue(copy, r.Rebind(v));
            }
        };
    }

    private Delegate RebindDelegate(Delegate d)
    {
        if (!d.HasSingleTarget)
        {
            var list = d.GetInvocationList();
            var parts = new Delegate[list.Length];
            var changed = false;
            for (var i = 0; i < list.Length; i++)
            {
                parts[i] = RebindDelegate(list[i]);
                changed |= !ReferenceEquals(parts[i], list[i]);
            }
            var combined = changed ? Delegate.Combine(parts)! : d;
            _memo[d] = combined;
            return combined;
        }

        if (d.Target is null)
        {
            _memo[d] = d;
            return d;
        }

        // "The players in the game" (a GameServices / continuous-effects
        // players provider, captured when the card was built): in the copy it
        // is the copy's players. Recognised by what it returns now — exactly
        // the game's players — not by who made it.
        if (MayProvidePlayers(d.GetType()) && AllPlayersProvider(d) is { } players)
        {
            _memo[d] = players;
            return players;
        }

        var target = Rebind(d.Target);
        Delegate result;
        if (ReferenceEquals(target, d.Target)) result = d;
        else if (SetTarget is { } set)
        {
            // The same delegate (method, invoke stub) over the copied target.
            result = (Delegate)MemberwiseCloneOf(d);
            set(result, target!);
        }
        else result = Delegate.CreateDelegate(d.GetType(), target, d.Method);
        _memo[d] = result;
        if (!ReferenceEquals(result, d))
            foreach (var carry in SimSideTables.For(d.GetType())) carry(d, result, this);
        return result;
    }

    private static readonly ConcurrentDictionary<Type, bool> PlayersProviderTypes = new();

    /// <summary>A delegate type that takes nothing and returns a players collection.</summary>
    private static bool MayProvidePlayers(Type delegateType) => PlayersProviderTypes.GetOrAdd(delegateType, static t =>
    {
        var invoke = t.GetMethod("Invoke");
        return invoke is not null && invoke.GetParameters().Length == 0
            && typeof(IEnumerable<Player>).IsAssignableFrom(invoke.ReturnType);
    });

    /// <summary>Sets a single-target delegate's target (its <c>_target</c> field), compiled once; null when the runtime has no such field.</summary>
    private static readonly Action<Delegate, object>? SetTarget = BuildSetTarget();

    private static Action<Delegate, object>? BuildSetTarget()
    {
        var field = typeof(Delegate).GetField("_target", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null || field.FieldType != typeof(object)) return null;
        var dm = new System.Reflection.Emit.DynamicMethod("SetDelegateTarget", null, [typeof(Delegate), typeof(object)],
            typeof(SimRebinder).Module, skipVisibility: true);
        var il = dm.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
        il.Emit(System.Reflection.Emit.OpCodes.Stfld, field);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        return (Action<Delegate, object>)dm.CreateDelegate(typeof(Action<Delegate, object>));
    }

    /// <summary>
    /// A parameterless delegate returning a players collection that holds
    /// exactly the copied game's players: a delegate of the same type
    /// returning the copy's players in the same order. Null otherwise.
    /// </summary>
    private Delegate? AllPlayersProvider(Delegate d)
    {
        var rt = d.Method.ReturnType;
        if (!typeof(IEnumerable<Player>).IsAssignableFrom(rt) || d.Method.GetParameters().Length != 0) return null;
        object? result;
        try { result = d.DynamicInvoke(); }
        catch (TargetInvocationException) { return null; }
        if (result is not IEnumerable<Player> now) return null;
        var list = now.ToList();
        if (list.Count != _players.Count || list.Distinct().Count() != list.Count || !list.All(_players.ContainsKey)) return null;
        var copy = list.Select(p => _players[p]).ToArray();
        object value = rt.IsAssignableFrom(typeof(Player[])) ? copy : Activator.CreateInstance(rt, (IEnumerable<Player>)copy)!;
        var get = typeof(Fixed).GetMethod(nameof(Fixed.Get))!.MakeGenericMethod(rt);
        return Delegate.CreateDelegate(d.GetType(), new Fixed(value), get);
    }

    /// <summary>A fixed value behind a delegate.</summary>
    private sealed class Fixed(object value)
    {
        public T Get<T>() => (T)value;
    }

    private Array RebindArray(Array a)
    {
        // An empty array cannot change: share it (Array.Empty, a list's
        // initial store).
        if (a.Length == 0) return a;
        var copy = (Array)a.Clone();
        _memo[a] = copy;
        if (copy is object?[] refs)
        {
            for (var i = 0; i < refs.Length; i++)
                if (refs[i] is { } e) refs[i] = Rebind(e);
            return copy;
        }
        var et = a.GetType().GetElementType()!;
        if (!MayHoldReference(et)) return copy;
        for (var i = 0; i < copy.Length; i++)
            copy.SetValue(Rebind(copy.GetValue(i)), i);
        return copy;
    }

    private object RebindHashed(object o, Type t)
    {
        var args = t.GetGenericArguments();
        var comparer = t.GetProperty("Comparer")!.GetValue(o);
        var copy = Activator.CreateInstance(t, comparer)!;
        _memo[o] = copy;
        if (args.Length == 2)
        {
            var dict = (IDictionary)copy;
            foreach (DictionaryEntry e in (IDictionary)o)
                dict[Rebind(e.Key)!] = Rebind(e.Value);
        }
        else
        {
            var add = t.GetMethod("Add")!;
            var arg = new object?[1];
            foreach (var item in (IEnumerable)o)
            {
                arg[0] = Rebind(item);
                add.Invoke(copy, arg);
            }
        }
        return copy;
    }

    private static readonly Func<object, object> MemberwiseCloneOf =
        (Func<object, object>)typeof(object)
            .GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate(typeof(Func<object, object>));
}
