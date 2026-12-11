using FluentAssertions;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Definitions;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// What each family's cells of the six scenarios (spec 4.7) play: every distinct frame that holds one of the family's readings,
/// in the real activated frame, under the scenario's game. A failure names the frame (its readings are the pool's).
/// </summary>
public static class NodeCells
{
    private static IReadOnlyList<ActivatedAbilityDef> Frames<TNode>(TreeProof<TNode> proof)
        where TNode : notnull, IEquatable<TNode> => [.. proof.Cases.Select(proof.Wrap).Distinct()];

    public static async Task Baseline<TNode>(TreeProof<TNode> proof)
        where TNode : notnull, IEquatable<TNode>
    {
        var runner = ProofRunner.For(proof);
        foreach (var reading in runner.Cases) await runner.Baseline(reading);
    }

    /// <summary>Every frame under <paramref name="variant"/>: the control change, three seats, the leaving of the source or the targets, a replacement.</summary>
    public static async Task Under<TNode>(TreeProof<TNode> proof, Variant variant)
        where TNode : notnull, IEquatable<TNode>
    {
        var frames = Frames(proof).Where(f => variant != Variant.TargetLeaves || f.Targets.Count > 0).ToList();
        // A family none of whose frames has a target has no target to leave: the source leaving is its whole scenario.
        if (variant == Variant.TargetLeaves && frames.Count == 0) return;
        frames.Should().NotBeEmpty($"the family has frames to play under {variant}");
        var failures = new List<string>();
        // Every way to pay a hybrid or a Phyrexian symbol is played (CR 107.4e-f).
        foreach (var (tree, choice) in frames.SelectMany(f => Enumerable.Range(0, ManaPayment.Choices(string.Concat(f.Costs.OfType<CostDef.Mana>().Select(c => c.Cost)))).Select(c => (f, c))))
        {
            try
            {
                using var scene = new Scene(variant == Variant.ThreeSeats ? 3 : 2);
                TestGame game = scene.Game;
                game.Players.Should().HaveCount(variant == Variant.ThreeSeats ? 3 : 2, "the seats of the scenario");
                var run = AbilityRun.Arrange(scene, tree, variant, choice);
                await run.Play(tree);
                run.Check();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failures.Add($"{Describe(tree)}: {e.Message}");
            }
        }
        failures.Should().BeEmpty($"{variant} must pass every one of the {frames.Count} generated frames");
    }

    /// <summary>Play every reading through a real copy of the definition-built permanent (CR 707.2).</summary>
    public static Task Copied<TNode>(TreeProof<TNode> proof)
        where TNode : notnull, IEquatable<TNode> => Under(proof, Variant.Copy);

    private static string Describe(ActivatedAbilityDef tree) =>
        $"[{string.Join(", ", tree.Costs.Select(c => c.GetType().Name))}] {tree.Effect.GetType().Name} ({tree.Targets.Count} target(s))";
}
