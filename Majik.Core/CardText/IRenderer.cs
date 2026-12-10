using Majik.Core.Targeting;

namespace Majik.Core.CardText;

/// <summary>What a family's render asks for its slots: the printed text of a sub-node. The renderer of
/// an ability knows that ability's targets, so a node that names a target slot can say it.</summary>
public interface IRenderer
{
    string Render<TNode>(NodeKind kind, TNode node)
        where TNode : notnull, IEquatable<TNode>;

    /// <summary>The target of the ability being rendered, by slot.</summary>
    TargetSpec Target(int slot);

    /// <summary>The ability's targets, before its phrases are rendered (a frame sets them).</summary>
    void UseTargets(IReadOnlyList<TargetSpec> targets);
}
