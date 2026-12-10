namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// The test side of a node family (line-shape proof design 4.2): what a generated game needs
/// from the node. A family is proved when its pool readings pass <see cref="Check"/> after
/// <see cref="Play"/> in the scene <see cref="Arrange"/> made, and when every mutation of a
/// reading fails the same check (4.10).
/// </summary>
/// <remarks>
/// The design lists <c>Arrange</c>, <c>Check</c> and <c>Mutations</c>. <c>Play</c> is the
/// smallest frame that holds the node, and is here because a mutation is played in the scene
/// of the original: the same scene, the mutant node, the original's check. Step L11 replaces
/// it with the proved frames. <c>Check</c> also takes the scene, for what the arrangement noted.
/// </remarks>
public interface INodeProof<TNode>
    where TNode : notnull, IEquatable<TNode>
{
    /// <summary>The family this proves (<see cref="Majik.Core.CardText.INodeFamily.Id"/>).</summary>
    string FamilyId { get; }

    /// <summary>Every distinct reading the pool prints. The catalog and the grammar give it
    /// (steps L7, L8); until they land, a family names the readings of the cards it was built from.</summary>
    IEnumerable<TNode> PoolReadings { get; }

    /// <summary>The readings the generated <c>Baseline</c> theory plays. All of the pool's, always:
    /// a family that plays fewer fails <c>EveryReading_IsPlayed</c>.</summary>
    IEnumerable<TNode> Cases => PoolReadings;

    /// <summary>The partition a reading belongs to (one of <see cref="Majik.Core.CardText.FamilyInfo.PartitionsOrDefault"/>).</summary>
    string PartitionOf(TNode node) => "";

    /// <summary>Make it possible: the objects and resources the node needs, and the near misses.</summary>
    void Arrange(TNode node, Scene scene);

    /// <summary>The node applied in the smallest frame that holds it.</summary>
    Task Play(TNode node, Scene scene);

    /// <summary>What must be true once it has happened. Throws when it is not.</summary>
    void Check(TNode node, Scene scene, Snapshot before, Snapshot after);

    /// <summary>The same node with one field changed.</summary>
    IEnumerable<TNode> Mutations(TNode node);
}
