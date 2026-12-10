using System.Text.RegularExpressions;
using Majik.Core.CardText;
using Majik.Core.Abilities;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.Api.Tests.Families.Fixtures;

/// <summary>
/// The worked example of the proof framework (step L6): "You gain N life." as a typed node. The
/// definition records of step L5 are not here yet, so this is a fixture record that carries its
/// own behaviour, the way L5's records will. It is proved in all six scenarios by
/// <see cref="GainLifeFixtureProofTests"/>, which includes the three-seat cell of a node that names
/// no player.
/// </summary>
public sealed record GainLifeNode(int Amount)
{
    /// <summary>The instruction, for <paramref name="you"/> as its controller (CR 119.3, 119.6).</summary>
    public IEffect Effect(Player you) => Fx.Inline($"you gain {Amount} life", () => Fx.GainLife(you, Amount));
}

public sealed partial class GainLifeFixtureFamily : INodeFamily<GainLifeNode>
{
    public const string FamilyId = "fixture.gain-life";

    [GeneratedRegex(@"^You gain (\d+) life\.$")]
    private static partial Regex Printed();

    public string Id => FamilyId;

    public NodeKind Kind => NodeKind.Effect;

    public Type NodeType => typeof(GainLifeNode);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 119.3", "CR 119.6", "CR 109.5"],
        Item = "Majik-Gaming/majik#5376",
    };

    public GainLifeNode? Read(Phrase phrase, IGrammar grammar) =>
        Printed().Match(phrase.Text) is { Success: true } m && int.Parse(m.Groups[1].Value) is > 0 and var amount ? new GainLifeNode(amount) : null;

    public string Render(GainLifeNode node, IRenderer renderer) => $"You gain {node.Amount} life.";
}

/// <summary>What the family needs from a generated game: the instruction as a spell's effect, in a scene with nothing else.</summary>
public sealed class GainLifeFixtureProof : INodeProof<GainLifeNode>
{
    public string FamilyId => GainLifeFixtureFamily.FamilyId;

    // What the pool prints in a one-line "you gain N life" (Venerable Monk, Healer of the Glade, Sacred Nectar).
    public IEnumerable<GainLifeNode> PoolReadings => [new(2), new(3), new(4)];

    public void Arrange(GainLifeNode node, Scene scene)
    {
        // Nothing beyond the slots: the instruction needs no object and no resource.
    }

    public async Task Play(GainLifeNode node, Scene scene)
    {
        var game = scene.Game;
        game.PushSpell(scene.You, game.Game.CreateCard(scene.You, "Shock"), node.Effect(scene.You));
        await game.ResolveAsync();
    }

    public void Check(GainLifeNode node, Scene scene, Snapshot before, Snapshot after)
    {
        FluentAssertions.AssertionExtensions.Should(after[0].Life).Be(before[0].Life + node.Amount, "the controller gains exactly that much");
        ScenarioKit.Unchanged(before, after, 1);
    }

    public IEnumerable<GainLifeNode> Mutations(GainLifeNode node) => [node with { Amount = node.Amount + 1 }, node with { Amount = node.Amount - 1 }];
}
