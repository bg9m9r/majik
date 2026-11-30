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
    private readonly Dictionary<object, object> _memo = new(ReferenceEqualityComparer.Instance);

    internal SimRebinder(IReadOnlyDictionary<Guid, ICard> cards, IReadOnlyDictionary<Player, Player> players)
    {
        _cards = cards;
        _players = players;
    }

    /// <summary>How the copy treats an object of a type.</summary>
    internal enum Kind
    {
        /// <summary>Immutable or a game service: the copy shares it.</summary>
        Shared,
        /// <summary>A card: replaced by the copy's card with the same id.</summary>
        Card,
        /// <summary>A player: replaced by the copy's player.</summary>
        Player,
        /// <summary>A delegate: re-created over a copy of its target.</summary>
        Delegate,
        /// <summary>An array: copied element by element.</summary>
        Array,
        /// <summary>A hashed collection (Dictionary, HashSet): rebuilt, since keys change identity.</summary>
        Hashed,
        /// <summary>Anything else: copied field by field.</summary>
        Copy,
    }

    private static readonly ConcurrentDictionary<Type, Kind> KindCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> FieldCache = new();

    /// <summary>
    /// Types the copy shares. Services hold the whole game they belong to;
    /// effects reach them through the game they resolve in, never through a
    /// copy. Value objects listed here are immutable.
    /// </summary>
    private static readonly Type[] SharedBases =
    [
        typeof(Majik.Core.Events.IEventBus),
        typeof(Majik.Core.Events.EventBus),
        typeof(Majik.Core.Effects.ReplacementBus),
        typeof(Majik.Core.Effects.ContinuousEffectsService),
        typeof(Majik.Core.Abilities.TriggerManager),
        typeof(Majik.Core.Services.ZoneService),
        typeof(Majik.Core.Stack.Stack),
        typeof(Majik.Core.Rules.StateBasedActions),
        typeof(Majik.Core.CardData.GameServices),
        typeof(Majik.Core.CardData.ICardRepository),
        typeof(Majik.Core.Players.Agents.IPlayerAgent),
        typeof(Majik.Core.Random.GameRandom),
        typeof(Majik.Core.ValueObjects.ManaCost),
        typeof(Majik.Core.ValueObjects.ManaPool),
    ];

    /// <summary>The treatment of <paramref name="t"/> (cached).</summary>
    internal static Kind Classify(Type t) => KindCache.GetOrAdd(t, ClassifyUncached);

    private static Kind ClassifyUncached(Type t)
    {
        if (t.IsPrimitive || t.IsEnum || t.IsPointer || t == typeof(string) || t == typeof(decimal)
            || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan) || t == typeof(Guid))
            return Kind.Shared;
        if (typeof(Card).IsAssignableFrom(t)) return Kind.Card;
        if (typeof(Player).IsAssignableFrom(t)) return Kind.Player;
        if (typeof(Delegate).IsAssignableFrom(t)) return Kind.Delegate;
        if (t.IsArray) return Kind.Array;
        if (typeof(MemberInfo).IsAssignableFrom(t) || typeof(Module).IsAssignableFrom(t) || typeof(Assembly).IsAssignableFrom(t))
            return Kind.Shared;
        foreach (var b in SharedBases)
            if (b.IsAssignableFrom(t)) return Kind.Shared;
        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            if (def == typeof(Dictionary<,>) || def == typeof(HashSet<>)) return Kind.Hashed;
        }
        var ns = t.Namespace ?? "";
        if (ns.StartsWith("System", StringComparison.Ordinal))
        {
            // Plain collections, tuples, boxes and lock objects are copied; the
            // rest of the runtime (tasks, threading, weak tables, comparers,
            // regexes, lazies) is shared.
            if (t == typeof(object)) return Kind.Copy;
            if (ns == "System.Collections.Generic" && t.IsGenericType)
            {
                var def = t.GetGenericTypeDefinition();
                if (def == typeof(List<>) || def == typeof(KeyValuePair<,>) || def == typeof(Queue<>)
                    || def == typeof(Stack<>) || def == typeof(LinkedList<>) || def == typeof(LinkedListNode<>)
                    || def == typeof(SortedList<,>) || def == typeof(SortedSet<>) || def == typeof(SortedDictionary<,>))
                    return Kind.Copy;
                return Kind.Shared;
            }
            if (ns == "System" && t.IsGenericType)
            {
                var name = t.Name;
                if (name.StartsWith("Tuple`", StringComparison.Ordinal) || name.StartsWith("ValueTuple`", StringComparison.Ordinal)
                    || name.StartsWith("Nullable`", StringComparison.Ordinal) || name.StartsWith("StrongBox", StringComparison.Ordinal))
                    return Kind.Copy;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(StrongBox<>)) return Kind.Copy;
            if (ns == "System.Collections.ObjectModel" && t.IsGenericType) return Kind.Copy;
            return Kind.Shared;
        }
        // A struct with no field that can hold a reference needs no work; a
        // class with no instance field at all (a stateless strategy, the
        // compiler's cache of capture-free lambdas) has nothing to copy.
        if (t.IsValueType && Fields(t).Length == 0) return Kind.Shared;
        if (!t.IsValueType && !HasInstanceFields(t)) return Kind.Shared;
        return Kind.Copy;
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
        var t = o.GetType();
        var kind = Classify(t);
        switch (kind)
        {
            case Kind.Shared:
                return o;
            case Kind.Card:
                return _cards.TryGetValue(((Card)o).InstanceId, out var cc) ? cc : o;
            case Kind.Player:
                return _players.TryGetValue((Player)o, out var cp) ? cp : o;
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

        if (t.IsValueType)
        {
            // A boxed struct: copy the box, rebind its fields in place.
            var box = RuntimeHelpers.GetUninitializedObject(t);
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                f.SetValue(box, f.GetValue(o));
            foreach (var f in Fields(t)) f.SetValue(box, Rebind(f.GetValue(box)));
            return box;
        }

        var copy = MemberwiseCloneOf(o);
        _memo[o] = copy;
        foreach (var f in Fields(t))
        {
            var v = f.GetValue(o);
            if (v is null) continue;
            var r = Rebind(v);
            if (!ReferenceEquals(r, v) || f.FieldType.IsValueType) f.SetValue(copy, r);
        }
        return copy;
    }

    private Delegate RebindDelegate(Delegate d)
    {
        var list = d.GetInvocationList();
        if (list.Length > 1)
        {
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
        if (AllPlayersProvider(d) is { } players)
        {
            _memo[d] = players;
            return players;
        }

        var target = Rebind(d.Target);
        var result = ReferenceEquals(target, d.Target) ? d : Delegate.CreateDelegate(d.GetType(), target, d.Method);
        _memo[d] = result;
        return result;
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
