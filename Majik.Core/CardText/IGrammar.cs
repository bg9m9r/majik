using Majik.Core.Targeting;

namespace Majik.Core.CardText;

/// <summary>What a family's reader asks for its slots: the node of a kind that reads a sub-phrase,
/// or null (line-shape proof design 4.2). One <see cref="Grammar.Session"/> reads one ability: the
/// targets its phrases name are the ability's own (CR 115.1, 602.2b), declared as they are read.</summary>
public interface IGrammar
{
    TNode? Read<TNode>(NodeKind kind, Phrase phrase)
        where TNode : notnull, IEquatable<TNode>;

    /// <summary>The ability being read has a target (CR 115.1): returns its slot, the index an
    /// <see cref="Definitions.Affected.Target"/> names (CR 115.3: one slot for each "target" printed).</summary>
    int DeclareTarget(TargetSpec spec);

    /// <summary>The targets declared so far, in slot order.</summary>
    IReadOnlyList<TargetSpec> Targets { get; }
}
