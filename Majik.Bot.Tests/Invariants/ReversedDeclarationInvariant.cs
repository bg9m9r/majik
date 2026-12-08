namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// CR 732.1 — an attack or block declaration whose cost is not paid is
/// reversed: the game is the state it was in when the player was asked to
/// declare.
/// </summary>
public sealed class ReversedDeclarationInvariant : IInvariant
{
    public string Rule => "732.1";
    public string Description => "after a reversed declaration the state is the state before it";
    public CheckPoint When => CheckPoint.All;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        foreach (var (by, before, after) in game.ReversedDeclarations)
        {
            if (after == before) continue;
            var differences = after.Split('\n').Except(before.Split('\n')).Select(line => line.Trim());
            yield return new Finding("reversed declaration left a change", $"{by.Name} {game.Where}",
                string.Join(" / ", differences));
        }
        game.ReversedDeclarations.Clear();
    }
}
