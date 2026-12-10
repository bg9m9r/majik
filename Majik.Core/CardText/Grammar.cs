using System.Reflection;
using Majik.Core.CardData;
using Majik.Core.Targeting;

namespace Majik.Core.CardText;

/// <summary>
/// The one grammar (line-shape proof design 6): the registered node families, asked for a phrase of a kind. A family
/// reads a whole phrase or nothing; a phrase two families read to different nodes is a conflict, never "the first
/// of several" (4.4). One <see cref="Session"/> reads or renders one ability and keeps its targets.
/// </summary>
public sealed class Grammar
{
    private readonly IReadOnlyList<Entry> _entries;

    public Grammar(IEnumerable<INodeFamily> families) =>
        _entries = [.. families.Select(f => new Entry(f))];

    /// <summary>The families of the engine's own assembly.</summary>
    public static Grammar Engine { get; } = new(NodeFamilyRegistry.Discover(typeof(Grammar).Assembly));

    public IReadOnlyList<INodeFamily> Families => [.. _entries.Select(e => e.Family)];

    public Session Start(CardEntity? card = null) => new(this, card);

    /// <summary>A line of a card read whole into an ability, or null. The card's own name and "this ..." are read as
    /// <see cref="SelfReference.Mark"/> (it is the card's own, not the node's).</summary>
    public TNode? ReadLine<TNode>(string line, CardEntity card, out Session session)
        where TNode : notnull, IEquatable<TNode>
    {
        session = Start(card);
        return session.Read<TNode>(NodeKind.Ability, new Phrase(SelfReference.Normalise(line, card), card));
    }

    private sealed class Entry
    {
        private readonly Func<Phrase, IGrammar, object?> _read;
        private readonly Func<object, IRenderer, string> _render;

        public Entry(INodeFamily family)
        {
            Family = family;
            var contract = family.GetType().GetInterfaces()
                .Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(INodeFamily<>));
            var read = contract.GetMethod("Read")!;
            var render = contract.GetMethod("Render")!;
            _read = (phrase, grammar) => read.Invoke(family, [phrase, grammar]);
            _render = (node, renderer) => (string)render.Invoke(family, [node, renderer])!;
        }

        public INodeFamily Family { get; }

        public object? Read(Phrase phrase, IGrammar grammar) =>
            Unwrap(() => _read(phrase, grammar));

        public string Render(object node, IRenderer renderer) => Unwrap(() => _render(node, renderer))!;

        // A family's own exception, not the reflection wrapper's.
        private static T Unwrap<T>(Func<T> call)
        {
            try { return call(); }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>Two families read one phrase to different nodes.</summary>
    public sealed class ConflictException(string phrase, IReadOnlyList<string> families)
        : InvalidOperationException($"\"{phrase}\" is read to different nodes by {string.Join(" and ", families)}.");

    /// <summary>One ability being read or rendered: its targets and its card.</summary>
    public sealed class Session : IGrammar, IRenderer
    {
        private readonly Grammar _grammar;
        private readonly List<TargetSpec> _targets = [];

        internal Session(Grammar grammar, CardEntity? card)
        {
            _grammar = grammar;
            Card = card;
        }

        public CardEntity? Card { get; }

        public IReadOnlyList<TargetSpec> Targets => _targets;

        public TNode? Read<TNode>(NodeKind kind, Phrase phrase)
            where TNode : notnull, IEquatable<TNode>
        {
            phrase = phrase with { Card = phrase.Card ?? Card };
            var found = new List<(string Family, TNode Node, List<TargetSpec> Declared)>();
            var mark = _targets.Count;
            foreach (var entry in _grammar._entries.Where(e => e.Family.Kind == kind && typeof(TNode).IsAssignableFrom(e.Family.NodeType)))
            {
                var node = entry.Read(phrase, this);
                // A trial declares no target for good: what the family that read declared is kept and declared again below.
                var declared = _targets.GetRange(mark, _targets.Count - mark);
                _targets.RemoveRange(mark, _targets.Count - mark);
                if (node is TNode read) found.Add((entry.Family.Id, read, declared));
            }

            if (found.Count == 0) return default;
            if (found.Select(f => f.Node).Distinct().Count() > 1)
                throw new ConflictException(phrase.Text, [.. found.Select(f => f.Family)]);
            // The winner is not read a second time: its node and the targets it declared are the reading.
            _targets.AddRange(found[0].Declared);
            return found[0].Node;
        }

        public int DeclareTarget(TargetSpec spec)
        {
            _targets.Add(spec);
            return _targets.Count - 1;
        }

        public string Render<TNode>(NodeKind kind, TNode node)
            where TNode : notnull, IEquatable<TNode>
        {
            var type = node.GetType();
            var families = _grammar._entries.Where(e => e.Family.Kind == kind && e.Family.NodeType == type).ToList();
            if (families.Count == 0)
                families = [.. _grammar._entries.Where(e => e.Family.Kind == kind && e.Family.NodeType.IsAssignableFrom(type))];
            if (families.Count != 1)
                throw new InvalidOperationException($"{type.Name} has {families.Count} families of kind {kind} to render it.");
            return families[0].Render(node, this);
        }

        public TargetSpec Target(int slot) => _targets[slot];

        public void UseTargets(IReadOnlyList<TargetSpec> targets)
        {
            _targets.Clear();
            _targets.AddRange(targets);
        }
    }
}
