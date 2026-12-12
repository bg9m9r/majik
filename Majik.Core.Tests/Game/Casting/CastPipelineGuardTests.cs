using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Game.Casting;
using Xunit;

namespace Majik.Core.Tests.Game.Casting;

/// <summary>
/// CR 601.2 — casting is the steps of <see cref="CastPipeline"/>, and costs are
/// paid in one of them, after the last that can ask or be cancelled (#4603,
/// #4457).
/// </summary>
[Trait("Category", "Guard")]
public sealed class CastPipelineGuardTests
{
    [Fact]
    public void TheStages_AreCr601_2aTo601_2i_InOrder() =>
        CastPipeline.Stages.Select(s => s.Rule).Should().Equal(
            "abcdefghi".Select(step => $"601.2{step}"));

    /// <summary>The payment stage casting and activation share (#4605).</summary>
    [Fact]
    public void NothingButThePaymentStage_PaysACost()
    {
        var payment = new Regex(@"\b(PayActivated(?:Async)?|PayAtCast|PayLife|PayMana|PayComponents|ExecuteAsync)\(|\.Pay\(");
        var found = ProposalSources()
            .SelectMany(f => Code(f).Where(line => payment.IsMatch(line))
                .Select(line => $"{Path.GetFileName(f)}: {line.Trim()}"))
            // The companion special action (CR 116.2g) is not a cast.
            .Where(use => !use.StartsWith("SpellCastFlow.cs: ", StringComparison.Ordinal) || !use.Contains("ExecuteAsync(tax"))
            .ToList();

        found.Should().ContainSingle("a cost paid ahead of a step that can be cancelled would stay paid")
            .Which.Should().StartWith("PaymentStages.cs: ");
    }

    [Fact]
    public void PaymentAndStackStagesUseThePaymentDecisionContextForChoices()
    {
        var asking = ProposalSources()
            .Where(f => Path.GetFileName(f) is "PaymentStages.cs" or "PayCosts.cs" or "BecomeCast.cs" or "BecomeActivated.cs")
            .ToList();

        asking.Should().HaveCount(4);
        var player = new Regex(@"\bcontext\.Agent\b|\bagent\b|\bIPlayerAgent\b");
        asking.SelectMany(Code).Should().NotContain(line => player.IsMatch(line));
    }

    /// <summary>Every stage of casting and of activating, and what they share.</summary>
    private static IEnumerable<string> ProposalSources([CallerFilePath] string here = "")
    {
        var game = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "Majik.Core", "Game"));
        return new[] { "Casting", "Activating", "Proposals" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(game, folder), "*.cs"))
            .Append(Path.Combine(game, "SpellCastFlow.cs"));
    }

    private static IEnumerable<string> Code(string file) =>
        File.ReadLines(file).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal));
}
