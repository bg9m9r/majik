namespace Majik.Core.CardText;

/// <summary>What a family's reader asks for its slots: the node of a kind that reads a sub-phrase,
/// or null (line-shape proof design 4.2). The grammar of step L7 implements it.</summary>
public interface IGrammar
{
    TNode? Read<TNode>(NodeKind kind, Phrase phrase)
        where TNode : notnull, IEquatable<TNode>;
}
