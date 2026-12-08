using System.Reflection;
using System.Text;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Simulation;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// Issue 4757 — everything one game can reach, read off the objects by
/// reflection: from the game itself through its players, zones, cards,
/// services, last known information, "exiled with" links and whatever any of
/// them holds (abilities, effects, delegates and the closures behind them,
/// collections, arrays). A new field, a new kind of link or a new service is
/// walked without being listed.
///
/// <para>Two uses. <see cref="SharedWith"/>: what a simulated copy of a game
/// can reach of the game it copies. <see cref="Describe"/>: the whole state of
/// a game as text, to assert that nothing in it changed.</para>
/// </summary>
internal sealed class GameGraph
{
    /// <summary>Every object reached that is not an immutable value, with the first path to it.</summary>
    public Dictionary<object, string> Paths { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Objects reached only through an object judged immutable.</summary>
    private readonly HashSet<object> _insideImmutableOnly = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<object> _leavesWalked = new(ReferenceEqualityComparer.Instance);

    public static GameGraph Of(params object?[] roots)
    {
        var graph = new GameGraph();
        var queue = new Queue<(object Obj, string Path, bool Inside)>();
        foreach (var root in roots)
            if (root is not null) queue.Enqueue((root, root.GetType().Name, false));

        while (queue.Count > 0)
        {
            var (o, path, inside) = queue.Dequeue();
            var t = o.GetType();
            // An empty array cannot change.
            if (IsPlainValue(t) || o is ICardRepository or Array { Length: 0 } || IsComparer(t)) continue;

            if (SimRebinder.Classify(t) == SimRebinder.Kind.Leaf)
            {
                // Shared by design; walked through, so that a type wrongly
                // judged immutable that holds a card or a player is found.
                if (t.Assembly != typeof(SimRebinder).Assembly) continue;
                if (!t.IsValueType && !graph._leavesWalked.Add(o)) continue;
                foreach (var (child, name) in Children(o, t)) queue.Enqueue((child, $"{path}.{name}", true));
                continue;
            }

            if (!t.IsValueType)
            {
                if (graph.Paths.ContainsKey(o))
                {
                    // Reached before, but only inside an immutable: walk it
                    // again as the game's own.
                    if (inside || !graph._insideImmutableOnly.Remove(o)) continue;
                }
                else
                {
                    graph.Paths[o] = path;
                    if (inside) graph._insideImmutableOnly.Add(o);
                }
            }

            if (IsOpaque(t)) continue;
            foreach (var (child, name) in Children(o, t)) queue.Enqueue((child, $"{path}{name}", inside));
        }

        return graph;
    }

    /// <summary>
    /// What this game (a copy) can reach of <paramref name="live"/>: a card, a
    /// player, a zone or a service of the live game anywhere, and any other
    /// object that can change (an ability, a closure, a collection, a record of
    /// state) outside the immutable definitions both games share by design.
    /// </summary>
    public List<string> SharedWith(GameGraph live)
    {
        var shared = new List<string>();
        foreach (var (o, path) in Paths)
        {
            if (!live.Paths.ContainsKey(o)) continue;
            var identity = SimRebinder.Classify(o.GetType())
                is SimRebinder.Kind.Card or SimRebinder.Kind.Player or SimRebinder.Kind.Zone or SimRebinder.Kind.Service;
            if (!identity && _insideImmutableOnly.Contains(o)) continue;
            // A delegate cannot change; what it closes over can, and is walked.
            if (o is Delegate) continue;
            shared.Add($"{Name(o)} at {path} (live: {live.Paths[o]})");
        }

        shared.Sort(StringComparer.Ordinal);
        return shared;
    }

    /// <summary>
    /// The state of everything reached, one line an object: where it is first
    /// reached, its type and every field, a reference written as where the
    /// object it points to is first reached. Two descriptions of one game are
    /// equal exactly when no field of any object it reaches changed and no
    /// object was added or dropped; the lines that differ say what did.
    /// </summary>
    public string Describe()
    {
        var text = new StringBuilder();
        foreach (var (o, path) in Paths)
        {
            var t = o.GetType();
            text.Append(path).Append(" (").Append(t.Name).Append("):");
            if (o is Array array)
            {
                foreach (var element in array) text.Append(' ').Append(Value(element));
            }
            else if (o is Delegate d)
            {
                foreach (var part in d.GetInvocationList())
                    text.Append(' ').Append(part.Method.DeclaringType?.Name).Append('.').Append(part.Method.Name)
                        .Append('(').Append(Value(part.Target)).Append(')');
            }
            else
            {
                foreach (var field in AllFields(t).Where(f => !IsBookkeeping(f)))
                    text.Append(' ').Append(field.Name).Append('=').Append(Value(field.GetValue(o)));
            }

            text.Append('\n');
        }

        return text.ToString();

        string Value(object? v)
        {
            if (v is null) return "null";
            var t = v.GetType();
            if (IsPlainValue(t)) return v.ToString() ?? "";
            if (Paths.TryGetValue(v, out var at)) return $"<{at}>";
            if (!t.IsValueType) return t.Name; // an immutable value, shared
            var parts = AllFields(t).Select(f => $"{f.Name}={Value(f.GetValue(v))}");
            return $"{t.Name}({string.Join(",", parts)})";
        }
    }

    private static string Name(object o) => o switch
    {
        Card c => $"card {c.Name}",
        Player p => $"player {p.Name}",
        _ => o.GetType().Name,
    };

    private static IEnumerable<(object Child, string Name)> Children(object o, Type t)
    {
        switch (o)
        {
            case Delegate d:
                foreach (var part in d.GetInvocationList())
                    if (part.Target is { } target) yield return (target, $" -> {part.Method.DeclaringType?.Name}.{part.Method.Name}");
                yield break;
            case Array a:
                if (IsPlainValue(t.GetElementType()!)) yield break;
                var i = 0;
                foreach (var element in a)
                {
                    if (element is not null) yield return (element, $"[{i}]");
                    i++;
                }

                yield break;
        }

        foreach (var field in SimRebinder.Fields(t))
            if (!IsBookkeeping(field) && field.GetValue(o) is { } value) yield return (value, "." + Short(field.Name));
    }

    private static IEnumerable<FieldInfo> AllFields(Type t)
    {
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                yield return f;
    }

    private static bool IsComparer(Type t) =>
        t.Namespace?.StartsWith("System", StringComparison.Ordinal) == true
        && t.GetInterfaces().Any(i => i.IsGenericType
            && (i.GetGenericTypeDefinition() == typeof(IEqualityComparer<>) || i.GetGenericTypeDefinition() == typeof(IComparer<>)));

    /// <summary>A collection's lazily made views and its change counter, and
    /// an immutable value's memo of a pure function of itself (a mana cost's
    /// hybrid resolutions, which both games may share and either may be the
    /// first to ask for): not state.</summary>
    private static bool IsBookkeeping(FieldInfo f) =>
        (f.DeclaringType?.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true
            && f.Name is "_keys" or "_values" or "_version" or "_syncRoot")
        || (f.DeclaringType == typeof(Majik.Core.ValueObjects.ManaCost) && f.Name == "_hybridResolutions");

    private static bool IsPlainValue(Type t) =>
        t.IsPrimitive || t.IsEnum || t.IsPointer || t == typeof(string) || t == typeof(decimal) || t == typeof(Guid)
        || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan);

    /// <summary>
    /// A runtime object whose insides are the runtime's, not the game's (a
    /// task, a lock, a cancellation source): recorded, so that one shared by
    /// two games is found, but not walked into. The collections, tuples and
    /// boxes a game keeps its state in are walked field by field.
    /// </summary>
    private static bool IsOpaque(Type t)
    {
        if (t.IsArray || typeof(Delegate).IsAssignableFrom(t)) return false;
        var ns = t.Namespace ?? "";
        if (!ns.StartsWith("System", StringComparison.Ordinal)) return false;
        if (ns.StartsWith("System.Collections", StringComparison.Ordinal)) return false;
        var name = t.Name;
        return !(name.StartsWith("Tuple`", StringComparison.Ordinal) || name.StartsWith("ValueTuple`", StringComparison.Ordinal)
            || name.StartsWith("Nullable`", StringComparison.Ordinal) || name.StartsWith("StrongBox`", StringComparison.Ordinal)
            || name.StartsWith("Lazy`", StringComparison.Ordinal));
    }

    private static string Short(string field) =>
        field.StartsWith('<') && field.Contains(">k__BackingField", StringComparison.Ordinal) ? field[1..field.IndexOf('>')] : field;
}
