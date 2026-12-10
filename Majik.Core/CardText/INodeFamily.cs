namespace Majik.Core.CardText;

/// <summary>A node family seen without its node type: what the registry and the guards hold.</summary>
public interface INodeFamily
{
    /// <summary>"effect.destroy", "cost.sacrifice", "filter".</summary>
    string Id { get; }

    NodeKind Kind { get; }

    FamilyInfo Info { get; }

    /// <summary>The definition record the family reads into.</summary>
    Type NodeType { get; }
}

/// <summary>
/// One typed node family (line-shape proof design 4.2): a reader that takes a whole phrase or
/// nothing, and its render. A whole-line family (4.5) is one whose phrase is the line and whose
/// node is the whole ability.
/// </summary>
/// <typeparam name="TNode">The definition record. Immutable data.</typeparam>
public interface INodeFamily<TNode> : INodeFamily
    where TNode : notnull, IEquatable<TNode>
{
    /// <summary>The whole phrase or null; its slots are read through the grammar. Every value in the
    /// node comes from the text.</summary>
    TNode? Read(Phrase phrase, IGrammar grammar);

    /// <summary>The node back as printed text. A word the node does not carry cannot be rendered.</summary>
    string Render(TNode node, IRenderer renderer);
}
