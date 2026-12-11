using System.Reflection;

namespace Majik.Core.Api.Tests.Families;

/// <summary>An <see cref="INodeProof{TNode}"/> with its node type erased, so the guards can run any family.</summary>
public abstract class ProofRunner
{
    public abstract string FamilyId { get; }
    public abstract Type NodeType { get; }
    public abstract IReadOnlyList<object> PoolReadings { get; }
    public abstract IReadOnlyList<object> Cases { get; }
    public abstract string PartitionOf(object reading);
    public abstract IReadOnlyList<object> Mutations(object reading);

    /// <summary>Arrange, play and check one reading in a scene of its own. Throws when the check fails.</summary>
    public abstract Task Baseline(object reading);

    /// <summary>The scene of <paramref name="reading"/> with <paramref name="mutant"/> played and
    /// the reading's own check: true when it fails (the mutant is killed), false when it passes.</summary>
    public abstract Task<bool> Kills(object reading, object mutant);

    /// <summary>The public properties of the node record: the fields a mutation must change.</summary>
    public IReadOnlyList<PropertyInfo> Fields => [.. NodeType.GetProperties(BindingFlags.Public | BindingFlags.Instance)];

    public static ProofRunner For<TNode>(INodeProof<TNode> proof)
        where TNode : notnull, IEquatable<TNode> => new Typed<TNode>(proof);

    private sealed class Typed<TNode>(INodeProof<TNode> proof) : ProofRunner
        where TNode : notnull, IEquatable<TNode>
    {
        public override string FamilyId => proof.FamilyId;
        public override Type NodeType => typeof(TNode);
        public override IReadOnlyList<object> PoolReadings => [.. proof.PoolReadings.Cast<object>()];
        public override IReadOnlyList<object> Cases => [.. proof.Cases.Cast<object>()];
        public override string PartitionOf(object reading) => proof.PartitionOf((TNode)reading);
        public override IReadOnlyList<object> Mutations(object reading) => [.. proof.Mutations((TNode)reading).Cast<object>()];

        public override async Task Baseline(object reading)
        {
            var node = (TNode)reading;
            using var scene = new Scene();
            proof.Arrange(node, scene);
            var before = scene.Snapshot();
            await proof.Play(node, scene);
            proof.Check(node, scene, before, scene.Snapshot());
        }

        public override async Task<bool> Kills(object reading, object mutant)
        {
            using var scene = new Scene();
            var node = (TNode)reading;
            proof.Arrange(node, scene);
            var before = scene.Snapshot();
            try
            {
                await proof.Play((TNode)mutant, scene);
                proof.Check(node, scene, before, scene.Snapshot());
                return false;
            }
            catch (Exception e) when (e is Xunit.Sdk.XunitException or NotSupportedException or ArgumentException)
            {
                // The mutant failed the reading's own check, or the engine refuses to play a node with that value
                // (NotSupportedException, ArgumentException). Any other exception is a broken scene: it proves nothing and is let through.
                return true;
            }
        }
    }
}
