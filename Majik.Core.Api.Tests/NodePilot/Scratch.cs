using Majik.Core.CardText;
using Majik.Core.Definitions;
using Majik.Core.Api.Tests.Families;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.NodePilot;

public sealed class Scratch(ITestOutputHelper output)
{
    [Fact]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task EveryTree_Plain()
    {
        var trees = new Dictionary<string, ActivatedAbilityDef>();
        foreach (var line in PilotSlice.Lines)
        {
            var t = Grammar.Engine.ReadLine<ActivatedAbilityDef>(line.Printed, line.Card, out _);
            if (t is not null) trees.TryAdd(line.Normalised, t);
        }
        var failures = new List<(string Line, string Message)>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var only = Environment.GetEnvironmentVariable("PILOT_LINE");
        var variants = Environment.GetEnvironmentVariable("PILOT_VARIANTS")?.Split(',').Select(Enum.Parse<Variant>).ToArray() ?? [Variant.Plain];
        foreach (var variant in variants)
        foreach (var (line, tree) in trees.Where(t => only is null || t.Key == only))
        {
            try
            {
                using var scene = new Scene(variant == Variant.ThreeSeats ? 3 : 2);
                var run = AbilityRun.Arrange(scene, tree, variant);
                await run.Play(tree);
                run.Check();
            }
            catch (Exception e) { failures.Add((line, variant + " " + e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" "))); if (only is not null) output.WriteLine(e.ToString()); }
        }
        output.WriteLine($"{trees.Count} trees, {failures.Count} failures, {sw.Elapsed.TotalSeconds:F1}s");
        foreach (var g in failures.GroupBy(f => f.Message.Length > 150 ? f.Message[..150] : f.Message).OrderByDescending(g => g.Count()).Take(40))
            output.WriteLine($"{g.Count()}x {g.First().Message[..Math.Min(600, g.First().Message.Length)]}   e.g. {g.First().Line}");
    }
}
