using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Targeting;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #4602 (structural step 7.5) — a card says what it targets with one
/// <see cref="TargetSpec"/> (<c>TargetRequest.For</c>): the candidates
/// (CR 601.2c, 602.2b, 603.3d), the dry run and the CR 608.2b recheck are read
/// from it. <c>Majik.Core</c> builds no request any other way
/// (<see cref="OnlyTheSpecFactory_BuildsARequest"/>). What a spec still needs
/// beyond its phrase is counted per file against the checked-in list
/// <c>Targeting/target-pool-sites.tsv</c>, and the totals only fall
/// (<see cref="Ratchet"/>):
/// <list type="bullet">
///   <item><c>own-pool</c>: a converted request that keeps the standing of a
///   request with its own pool (<c>bringsItsPool: true</c>,
///   <see cref="Majik.Core.Players.Agents.TargetRequest.BringsItsPool"/>).</item>
///   <item><c>custom</c>: a spec whose filter is a function
///   (<see cref="Selector.Custom"/>,
///   <see cref="TargetSpec.Matching"/>). It takes no captured state, so the spec
///   stays data; each use is a filter the phrase reader does not model yet.</item>
/// </list>
/// A new site fails; a listed file whose count drops must lower its entry.
/// Regenerate the list with <c>MAJIK_UPDATE_TARGET_POOL_SITES=1</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class TargetSpecInFactoriesGuardTests(ITestOutputHelper output)
{
    private const string Table = "Majik.Core.Tests/Targeting/target-pool-sites.tsv";

    private static readonly (string Kind, Regex Shape, string DefinedIn)[] Kinds =
    {
        ("own-pool", new Regex(@"\bbringsItsPool:\s*true\b"), "Players/Agents/TargetRequest.cs"),
        ("custom", new Regex(@"\bSelector\.Custom(?:<[\w<>\[\], ]+>)?\(|\bTargetSpec\.Matching(?:<[\w<>\[\], ]+>)?\("), "Targeting/Selector.cs Targeting/TargetSpec.cs"),
    };

    /// <summary>A request names a pool only through its spec: nothing but
    /// <c>TargetRequest.For</c> writes <c>new TargetRequest(…)</c>, and no
    /// candidate function hangs off a request.</summary>
    [Fact]
    public void OnlyTheSpecFactory_BuildsARequest()
    {
        var direct = new Regex(@"\bnew (?:[\w]+\.)*TargetRequest\s*\(|\bTargetRequest\??\s+\w+\s*=\s*new\s*\(");
        var core = Path.Combine(Root(), "Majik.Core");

        Sources(core)
            .Where(f => f.Rel != "Players/Agents/TargetRequest.cs")
            .Where(f => f.Code.Any(direct.IsMatch))
            .Select(f => f.Rel)
            .Should().BeEmpty("a card declares its targets with a spec: TargetRequest.For(TargetSpec.Target(\"target …\")) (#4602)");
    }

    [Fact]
    public void NoNewHandWrittenTargetPool()
    {
        var found = Scan();
        var listPath = Path.Combine(Root(), Table);
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_TARGET_POOL_SITES") == "1")
        {
            File.WriteAllLines(listPath, new[] { "# kind\tfile\tcount (#4602; shrink-only; MAJIK_UPDATE_TARGET_POOL_SITES=1)" }
                .Concat(found.OrderBy(kv => kv.Key.Kind, StringComparer.Ordinal).ThenBy(kv => kv.Key.File, StringComparer.Ordinal)
                    .Select(kv => $"{kv.Key.Kind}\t{kv.Key.File}\t{kv.Value}")));
        }

        var listed = Rows(File.ReadAllText(listPath));

        foreach (var (kind, _, _) in Kinds)
        {
            var ofKind = found.Where(kv => kv.Key.Kind == kind).ToList();
            output.WriteLine($"CLASS {kind}: {ofKind.Sum(kv => kv.Value)} in {ofKind.Count} files " +
                $"({ofKind.Where(kv => kv.Key.File.StartsWith("CardData/Factories/", StringComparison.Ordinal)).Sum(kv => kv.Value)} in card factories)");
        }

        found.Where(kv => kv.Value > listed.GetValueOrDefault(kv.Key))
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({kv.Value}, listed {listed.GetValueOrDefault(kv.Key)})")
            .Should().BeEmpty(
                "a card declares its targets with a spec: TargetRequest.For(TargetSpec.Target(\"target …\")) (#4602); " +
                "a filter the phrase reader does not model is a static Selector.Custom, never a hand-written pool");
        listed.Where(kv => found.GetValueOrDefault(kv.Key) < kv.Value)
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({found.GetValueOrDefault(kv.Key)} of {kv.Value})")
            .Should().BeEmpty($"a listed site is gone: lower or remove its entry; {GeneratedTables.HowToRegenerate("targets")}");
    }

    [Fact]
    public void TheTotals_OnlyFall()
    {
        // Before the list existed there is nothing to compare with: it starts here.
        Ratchet.Rises("target-pool-sites", tree => Rows(tree.Read(Table) ?? Ratchet.Working.Read(Table))
                .GroupBy(kv => kv.Key.Kind, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value), StringComparer.Ordinal))
            .Should().BeEmpty("a hand-written target pool is replaced by a spec, never added (#4602)");
    }

    [Fact]
    public void DirectTargetTextReferences_OnlyFall()
    {
        var targetText = new Regex(@"\bTargetSpec\.Target\s*\(");
        Ratchet.Rises("direct-target-text", tree => new Dictionary<string, int>
        {
            ["engine"] = tree.FilesContaining("Majik.Core", ".cs", "TargetSpec.Target")
                .Sum(file => targetText.Matches(tree.Read(file) ?? string.Empty).Count),
        }).Should().BeEmpty("target phrases migrate to typed filters (#5566)");
    }

    /// <summary>The escape hatch is data too: a function that captures a
    /// player or a card would tie the spec to one game object, which is what
    /// the gatherers did.</summary>
    [Fact]
    public void ACustomFilter_TakesOnlyAFunctionWithNoCapturedState()
    {
        var captured = new List<object>();
        var capturing = () => Selector.Custom(_ => captured);
        capturing.Should().Throw<ArgumentException>();

        Selector.Custom(static view => view.Viewer.Zones.Battlefield.GetCards().Cast<object>().ToList())
            .Should().NotBeNull();

        var capturingWithArgument = () => Selector.Custom(1, (_, _) => captured);
        capturingWithArgument.Should().Throw<ArgumentException>();
    }

    /// <summary>The parameter of a custom filter is a constant of the card
    /// (a number, a subtype, a delegate of the definition), never a player, a
    /// card or the game: those come from the view, so a copied game reads its
    /// own.</summary>
    [Fact]
    public void ACustomFiltersArgument_IsNoGameObject()
    {
        using var game = new TestGame();
        var bears = game.Place(game.Alice, "Grizzly Bears");
        static IReadOnlyList<object> None<T>(SelectorView view, T argument) => Array.Empty<object>();

        ((Action)(() => Selector.Custom(game.Alice, None))).Should().Throw<ArgumentException>();
        ((Action)(() => Selector.Custom(bears, None))).Should().Throw<ArgumentException>();
        Selector.Custom(3, None).Should().NotBeNull();
    }

    /// <summary>What a custom filter is given: the game, the chooser as
    /// "you" (CR 109.5) and the source of the spell or ability, so "this
    /// creature" and "you control" need no captured object.</summary>
    [Fact]
    public void ACustomFilter_ReadsTheChooserAndTheSource()
    {
        using var game = new TestGame();
        var mine = game.Place(game.Alice, "Grizzly Bears");
        var source = game.Place(game.Alice, "Serra Angel");
        game.Place(game.Bob, "Grizzly Bears");
        var spec = new TargetSpec(
            Selector.Custom(static view => view.Viewer.Zones.Battlefield.GetCards()
                .Where(c => !ReferenceEquals(c, view.SourceCard)).Cast<object>().ToList()),
            1, 1, TargetRules.None) { Description = "another target permanent you control" };

        TargetEvaluator.Candidates(spec, game.Context(game.Alice), new TargetChooser(game.Alice, source))
            .Should().Equal(mine);
    }

    private static Dictionary<(string Kind, string File), int> Rows(string? table) =>
        Ratchet.Rows(table).ToDictionary(f => (Kind: f[0], File: f[1]), f => int.Parse(f[2]));

    private static Dictionary<(string Kind, string File), int> Scan()
    {
        var core = Path.Combine(Root(), "Majik.Core");
        var found = new Dictionary<(string Kind, string File), int>();
        foreach (var (rel, code) in Sources(core))
        {
            foreach (var (kind, shape, definedIn) in Kinds)
            {
                if (definedIn.Split(' ').Contains(rel)) continue;
                var n = code.Sum(l => shape.Matches(l).Count);
                if (n > 0) found[(kind, rel)] = n;
            }
        }
        return found;
    }

    /// <summary>Every source file of the engine with its comment lines
    /// dropped.</summary>
    private static IEnumerable<(string Rel, List<string> Code)> Sources(string core)
    {
        foreach (var path in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(core, path).Replace('\\', '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)) continue;
            yield return (rel, File.ReadLines(path).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToList());
        }
    }

    private static string Root([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
