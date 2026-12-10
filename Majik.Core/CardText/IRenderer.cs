namespace Majik.Core.CardText;

/// <summary>What a family's render asks for its slots: the printed text of a sub-node.</summary>
public interface IRenderer
{
    string Render<TNode>(NodeKind kind, TNode node)
        where TNode : notnull, IEquatable<TNode>;
}
