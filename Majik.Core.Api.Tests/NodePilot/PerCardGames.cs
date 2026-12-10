using System.Diagnostics;
using Majik.Core.CardText;
using Majik.Core.Definitions;
using Majik.Core.Api.Tests.Families;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// The generated per-card games of the pilot slice (L11, spec 4.9, 10.4): every pool card with a line of the slice is played in a real
/// game on the old route (the card built by its name) and, from the grammar's reading of its line, on the definition route (a card
/// built from the tree), under the plain scenario and under a control change, three seats and a copy. A card whose two routes disagree is
/// reported and is not claimed.
/// </summary>
[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
public sealed class PerCardGames(ITestOutputHelper output)
{
    public sealed record Game(string Card, int Number, string Line, ActivatedAbilityDef Tree, int Index);

    /// <summary>One game for each distinct (card, line) the grammar reads whole: its tree, and where the card's own ability stands among those with the same costs and targets.</summary>
    public static IReadOnlyList<Game> Games { get; } = Cut();

    private static IReadOnlyList<Game> Cut()
    {
        var games = new List<Game>();
        foreach (var group in PilotSlice.Lines.GroupBy(l => l.Card.Name))
        {
            var seen = new Dictionary<(int, int), int>();
            foreach (var line in group.OrderBy(l => l.Number))
            {
                var tree = Grammar.Engine.ReadLine<ActivatedAbilityDef>(line.Printed, line.Card, out _);
                if (tree is null) continue;
                var key = (tree.Costs.Count, tree.Targets.Count);
                seen[key] = seen.GetValueOrDefault(key);
                games.Add(new Game(line.Card.Name, line.Number, line.Normalised, tree, seen[key]++));
            }
        }

        return games;
    }

    private static async Task<string?> Run(Game game, Variant variant, bool byName, int index = 0)
    {
        try
        {
            using var scene = new Scene(variant == Variant.ThreeSeats ? 3 : 2);
            var run = byName
                ? AbilityRun.ArrangeCard(scene, game.Tree, variant, game.Card, index)
                : AbilityRun.Arrange(scene, game.Tree, variant);
            await run.Play(game.Tree);
            run.Check();
            return null;
        }
        catch (Exception e)
        {
            return $"{e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}";
        }
    }

    [Fact]
    public async Task EveryCard_PlainOnBothRoutes_Agreement()
    {
        var clock = Stopwatch.StartNew();
        var agree = 0;
        var noOldRoute = new List<string>();
        var disagree = new List<string>();
        foreach (var game in Games)
        {
            string? old = null;
            // The card may have several abilities of the line's shape: the line is on the old route when one of them does what it says.
            for (var index = 0; index < 8; index++)
            {
                var one = await Run(game, Variant.Plain, byName: true, index);
                if (one is null) { old = null; break; }
                if (index == 0) old = one;
                else if (one.Contains(" no more than ", StringComparison.Ordinal)) break;
            }

            var def = await Run(game, Variant.Plain, byName: false);
            if (old is null && def is null) agree++;
            else if (old is not null && old.Contains("; it has []", StringComparison.Ordinal) && !old.Contains("req=", StringComparison.Ordinal)) noOldRoute.Add($"{game.Card} line {game.Number}" + (def is null ? "" : $" [definition: {Cut(def)}]"));
            else disagree.Add($"{game.Card} line {game.Number} [{(old is null ? "old ok" : "old: " + Cut(old))} | {(def is null ? "definition ok" : "definition: " + Cut(def))}] {game.Line}");
        }

        output.WriteLine($"{Games.Count} games, {agree} agree, {noOldRoute.Count} have no ability on the old route, {disagree.Count} disagree, {clock.Elapsed.TotalSeconds:F1}s");
        foreach (var line in disagree) output.WriteLine(line);
    }

    private static string Cut(string s) => s.Length > 260 ? s[..260] : s;
}
