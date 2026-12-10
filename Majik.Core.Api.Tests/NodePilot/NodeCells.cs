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
        foreach (var tree in frames)
        {
            try
            {
                using var scene = new Scene(variant == Variant.ThreeSeats ? 3 : 2);
                TestGame game = scene.Game;
                game.Players.Should().HaveCount(variant == Variant.ThreeSeats ? 3 : 2, "the seats of the scenario");
                var run = AbilityRun.Arrange(scene, tree, variant);
                await run.Play(tree);
                run.Check();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new InvalidOperationException($"{variant}: {Describe(tree)}: {e.Message}", e);
            }
        }
    }

    /// <summary>The permanent is copied (CR 707.2): each reading that a card of the old route holds is played as a copy of that card, which the engine
    /// builds by the card's name. The readings no such card holds are those that only the definition route has.</summary>
    public static async Task Copied<TNode>(TreeProof<TNode> proof, Func<TNode, bool>? only = null)
        where TNode : notnull, IEquatable<TNode>
    {
        var played = new HashSet<(string, int)>();
        foreach (var reading in proof.Cases.Where(r => only?.Invoke(r) ?? true))
        {
            if (PerCardGames.OldRouteHolding(reading) is not { } holding) continue;
            var (game, index) = holding;
            if (!played.Add((game.Card, game.Number))) continue;
            var failure = await PerCardGames.Run(game, Variant.Copy, byName: true, index);
            failure.Should().BeNull($"{game.Card}: {game.Line}");
        }

        played.Should().NotBeEmpty("a card of the old route holds a reading of the family");
    }

    private static string Describe(ActivatedAbilityDef tree) =>
        $"[{string.Join(", ", tree.Costs.Select(c => c.GetType().Name))}] {tree.Effect.GetType().Name} ({tree.Targets.Count} target(s))";
}
