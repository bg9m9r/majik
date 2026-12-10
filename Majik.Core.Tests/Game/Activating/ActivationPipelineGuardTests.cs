using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Game.Activating;
using Xunit;

namespace Majik.Core.Tests.Game.Activating;

/// <summary>
/// CR 602.2 — an ability is activated by the stages of
/// <see cref="ActivationPipeline"/>, and an accepted action is dispatched in
/// one place (#4605, #4347). The payment stage it shares with casting is
/// guarded by <c>CastPipelineGuardTests</c>, and the ways onto the stack by
/// <c>TriggerTargetLegalityGuardTests</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ActivationPipelineGuardTests
{
    [Fact]
    public void TheStages_AreCr602_2a_Then601_2bTo601_2i() =>
        ActivationPipeline.Stages.Select(s => s.Rule).Should().Equal(
            "bcdefghi".Select(step => $"601.2{step}").Prepend("602.2a"));

    [Theory]
    // One priority loop is built, so one set of dispatchers exists.
    [InlineData(@"new (Majik\.Core\.Game\.)?PriorityLoop\(", "Majik.Core/Game/TurnDriver.cs")]
    // Only that dispatch proposes an activation or opens its cancel window.
    [InlineData(@"\bActivationPipeline\.RunAsync\(", "Majik.Core/Game/TurnDriver.cs")]
    [InlineData(@"\.BeginActivation\(", "Majik.Core/Game/TurnDriver.cs")]
    // A loyalty cost is paid as the cost of its activation (CR 606.4).
    [InlineData(@"\.PayLoyaltyCost\(", "Majik.Core/Costs/LoyaltyCost.cs")]
    // Nothing else says an ability was activated.
    [InlineData(@"\bnew (Majik\.Core\.Domain\.DomainEvents\.)?AbilityActivatedEvent\(", "Majik.Core/Game/Activating/BecomeActivated.cs")]
    // A player's mana ability is activated by the dispatch or by a payment.
    [InlineData(@"(?<!PriorityAction)\.ActivateManaAbility(?:Async)?\(", "Majik.Core/Game/TurnDriver.cs")]
    public void IsDoneInOnePlace(string use, string only)
    {
        var pattern = new Regex(use);
        var root = Root();
        var found = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Server", "Majik.Bot" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Select(file => (file, name: Path.GetRelativePath(root, file).Replace('\\', '/')))
            .Where(f => !f.name.Contains("/bin/") && !f.name.Contains("/obj/"))
            .Where(f => File.ReadLines(f.file).Any(line =>
                !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && pattern.IsMatch(line)))
            .Select(f => f.name);

        found.Should().Equal(only);
    }

    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
}
