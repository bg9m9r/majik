using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;

using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #4601 (structural step 7.4) — one evaluation of a target requirement.
/// Candidates when a spell is cast or an ability is put on the stack
/// (CR 601.2c, 602.2b, 603.3d), what the prompt offers and a client highlights,
/// whether the action can be taken at all (the dry run) and whether a target is
/// still legal on resolution (CR 608.2b) are all <c>TargetEvaluator</c> over the
/// request's <c>TargetSpec</c>. This guard fails when a second path appears:
/// <list type="bullet">
///   <item>a call to one of the primitives target legality is built from (a
///   gatherer read, a pool read, the targetability or kind check, the phrase
///   reader, the legacy predicate) in a file outside the evaluator, or more of
///   them in a listed file than its count (the list only shrinks; step 7.5,
///   #4602, empties the factory rows);</item>
///   <item>a site that answers a target question no longer going through the
///   evaluator;</item>
///   <item>the opt-in switch for the resolution recheck coming back.</item>
/// </list>
/// </summary>
public class TargetSpecGuardTests(ITestOutputHelper output)
{
    private static readonly Regex Primitive = new(
        @"\.CandidateGatherer\b(?!\s*=[^=>])|\bResolveCandidates\(|\bResolveLivePool\(|\bTargetableOnly\(|\bIsTargetableBy\(|\bIsLegalChoice\(|\bTargetCandidateService\.GatherCandidates\(|\bStillMeetsTextReadRequest\(|\bBuildLegalityPredicate\(|\bTargetLegality\.(IsLegal|EnumerateLegal)\(|\bTargetLegalityPredicate\b");

    /// <summary>The evaluator and the definitions it is built from.</summary>
    private static bool IsFunnel(string rel) =>
        rel is "Majik.Core/Targeting/TargetEvaluator.cs"
            or "Majik.Core/Targeting/Selector.cs"
            or "Majik.Core/Targeting/TargetLegality.cs"
            or "Majik.Core/Players/Agents/TargetRequest.cs"
        || rel.StartsWith("Majik.Core/Targeting/TargetCandidateService", StringComparison.Ordinal);

    /// <summary>Uses outside the evaluator today, with the reason. Counts only fall.</summary>
    private static readonly Dictionary<string, int> Baseline = new(StringComparer.Ordinal)
    {
        // Reads the pool of a prompt the engine already built (OfferOnly): the highlight, not a judgement.
        ["Majik.Core.Api/RemoteAgent.cs"] = 2,
        ["Majik.Core/Players/Agents/ChoiceRequest.cs"] = 1,
        ["Majik.Core/Players/Agents/SacrificeTradePolicy.cs"] = 1,
        ["Majik.Core/Players/Agents/TargetPoolDefaults.cs"] = 2,
        // A card's own prompt over a hand-made pool (step 7.5, #4602).
        ["Majik.Core/CardData/Factories/BloodthirstyAdversaryFactory.cs"] = 1,
        // The legacy declared-target gate (CastSpellAction.TargetSpec).
        ["Majik.Core/Rules/ActionValidator.cs"] = 1,
        // The legacy predicate of a spell built without the cast pipeline, copied to its copy.
        ["Majik.Core/Services/SpellCopier.cs"] = 2,
        // The legacy predicate (declaration and use), a slot with no requirement
        // recorded, and the retarget pool shown before the evaluator filters a pick.
        ["Majik.Core/Spells/Spell.cs"] = 5,
        // TargetableOnly (public, for the factory above), the legacy pool read
        // (ResolveLivePool) and the "synthesized" mark on the prompt.
        ["Majik.Core/Targeting/TargetCollection.cs"] = 6,
    };

    /// <summary>The sites that answer a target question; each reads the evaluator.</summary>
    private static readonly string[] Sites =
    {
        "Majik.Core/Targeting/TargetCollection.cs",   // candidates and the prompt (CR 601.2c, 602.2b, 603.3d)
        "Majik.Core/Targeting/TargetFeasibility.cs",  // the dry run
        "Majik.Core/Game/SpellCastFlow.cs",           // the dry run of a modal spell's modes (CR 700.2)
        "Majik.Core/Spells/Spell.cs",                 // CR 608.2b for spells; CR 115.7 redirects
        "Majik.Core/Abilities/TriggeredAbility.cs",   // CR 608.2b for triggered abilities
        "Majik.Core/Abilities/ActivatedAbility.cs",   // CR 608.2b for activated and loyalty abilities
        "Majik.Core/Abilities/ReflexiveTrigger.cs",
        "Majik.Core/Abilities/TargetedLoyalty.cs",
        "Majik.Core/Services/SpellCopier.cs",         // CR 707.10c new targets for a copy
    };

    private static string Root([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    private static int Uses(string text) =>
        text.Split('\n')
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .Sum(l => Primitive.Matches(l).Count);

    [Fact]
    public void TargetLegality_IsEvaluatedOnlyByTheEvaluator()
    {
        var root = Root();
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (IsFunnel(rel)) continue;
            var n = Uses(File.ReadAllText(file));
            if (n > 0) found[rel] = n;
        }

        output.WriteLine($"CLASS target-legality primitive uses outside the evaluator: {found.Values.Sum()} in {found.Count} files");
        foreach (var (file, n) in found.OrderBy(p => p.Key)) output.WriteLine($"  {file}: {n}");

        found.Where(p => !Baseline.TryGetValue(p.Key, out var allowed) || p.Value > allowed)
            .Select(p => $"{p.Key}: {p.Value} (allowed {Baseline.GetValueOrDefault(p.Key)})")
            .Should().BeEmpty("target legality is TargetEvaluator over a TargetSpec (#4601): use it, not a second path");
        Baseline.Where(p => found.GetValueOrDefault(p.Key) < p.Value)
            .Select(p => $"{p.Key}: {found.GetValueOrDefault(p.Key)} (listed {p.Value})")
            .Should().BeEmpty("a count that fell is lowered in the list");
    }

    [Fact]
    public void EverySiteThatAnswersATargetQuestion_ReadsTheEvaluator()
    {
        var root = Root();
        Sites.Where(rel => !File.ReadAllText(Path.Combine(root, rel)).Contains("TargetEvaluator.", StringComparison.Ordinal))
            .Should().BeEmpty("candidates, the dry run and the CR 608.2b recheck read one evaluation (#4601)");
    }

    [Fact]
    public void ResolutionRecheck_HasNoOptIn()
    {
        // CR 608.2b — every spell with targets is rechecked; the switch that made
        // the recheck optional is gone (#4601).
        typeof(Majik.Core.Spells.Spell).GetProperty("HasTargetLegalityRules").Should().BeNull();
        var resolver = File.ReadAllText(Path.Combine(Root(), "Majik.Core/Services/StackResolver.cs"));
        resolver.Should().NotContain("HasTargetLegalityRules");
    }
}
