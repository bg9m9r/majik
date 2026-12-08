using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #4611 — a target answer is judged by the decisions channel and nowhere else:
/// <c>ChooseTargets.Check</c> carries the whole legality, so the code that asks
/// reads the answer and does not look at whether it is allowed.
/// </summary>
public class TargetAnswerGuardTests
{
    private const string Judge = "Majik.Core/Decisions/TargetDecision.cs";

    private static string Root([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    private static IReadOnlyDictionary<string, string> Sources()
    {
        var root = Root();
        return new[] { "Majik.Core", "Majik.Core.Api" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToDictionary(
                f => Path.GetRelativePath(root, f).Replace('\\', '/'),
                f => string.Join('\n', File.ReadAllLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))));
    }

    private static IEnumerable<string> Using(string pattern) =>
        Sources().Where(s => Regex.IsMatch(s.Value, pattern)).Select(s => s.Key).Order(StringComparer.Ordinal);

    [Fact]
    public void TheRulesOnAChosenTarget_AreAskedOnlyByTheDecision()
    {
        // The per-object check of a chosen target: the evaluator that defines
        // it (it makes the pools) and the decision that judges an answer.
        Using(@"\bTargetEvaluator\.Admits\(").Should().Equal(Judge);
        // The rider on the targets together (CR 601.2c).
        Using(@"\bWithoutSetRiderRepeats\(").Should().Equal(
            Judge, "Majik.Core/Targeting/TargetCandidateService.State.cs");
    }

    [Fact]
    public void ATargetPrompt_IsPutToAnAgentByTheChannelAlone()
    {
        Using(@"\.ChooseTargetsAsync\(").Should().BeSubsetOf(new[]
        {
            "Majik.Core/Decisions/AgentDecider.cs",   // the channel
            // Decorators and agents that hand a prompt on.
            "Majik.Core.Api/BotReplay/RecordingPlayerAgent.cs",
            "Majik.Core.Api/BotReplay/ScriptedPlayerAgent.cs",
            "Majik.Core/Players/Agents/PlayerAgentTargetingExtensions.cs",
            // A card's or spell template's own prompt, asked through an agent
            // front and judged there; #4613 moves them to the channel.
            "Majik.Core/CardData/Factories/BloodthirstyAdversaryFactory.cs",
            "Majik.Core/CardData/SpellTemplates/Templates/Bespoke/RedirectTemplate.cs",
        });
    }

    [Fact]
    public void WhatAskedForTargets_DoesNotLookAtWhetherTheAnswerIsAllowed()
    {
        var asks = new Regex(@"(?<answer>\w+) = \(?await [^;]*?\.Ask\(\s*new [\w.]*ChooseTargets\(", RegexOptions.Singleline);
        var sites = Sources()
            .SelectMany(s => asks.Matches(s.Value).Select(m => (File: s.Key, Text: s.Value, Answer: m.Groups["answer"].Value)))
            .ToList();

        sites.Select(s => s.File).Should().BeEquivalentTo(
            "Majik.Core/Services/SpellCopier.cs", "Majik.Core/Targeting/TargetCollection.cs");
        sites.Where(s => Regex.IsMatch(s.Text,
                $@"\b{s.Answer}\??\.(Where|All|Any|Distinct|Contains|First|Except|Intersect)\b|\.(Contains|SequenceEqual)\({s.Answer}\b|\b{s.Answer}\.Count\s*[<!=]="))
            .Select(s => s.File)
            .Should().BeEmpty("the decision judges a target answer (ChooseTargets.Check)");
    }
}
