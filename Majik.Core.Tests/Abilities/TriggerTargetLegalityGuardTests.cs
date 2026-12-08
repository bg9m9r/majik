using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #4252 — every triggered ability reaches the stack through one place,
/// <c>TriggerManager.PutPendingTriggersOnStackAsync</c>, and that place
/// removes a trigger with a required target and no legal choice (CR 603.3d)
/// before it pushes. Every stack push in the engine is listed here with what
/// it pushes, so a new push site (a new kind of trigger put on the stack
/// some other way) fails this test until it is shown to apply CR 603.3d.
/// The CR 608.2b half lives in <c>TriggeredAbility.ResolveAsync</c>, which
/// every trigger resolves through.
/// </summary>
public sealed class TriggerTargetLegalityGuardTests
{
    /// <summary>Every stack push site: file and count, with what it pushes.</summary>
    private static readonly Dictionary<string, (int Count, string Pushes)> KnownPushSites = new(StringComparer.Ordinal)
    {
        ["Abilities/TriggerManager.cs"] = (2, "triggers: the async drain (checked below) and the sync drain, which the live path suppresses (PriorityManager.SuppressInternalTriggerDrain)"),
        ["Game/AbilityActivationFlow.cs"] = (1, "an activated ability (CR 602.2b: its targets are required at activation)"),
        ["Game/Casting/BecomeCast.cs"] = (1, "a spell (CR 601.2i)"),
        ["Game/TurnDriver.cs"] = (1, "a loyalty ability (CR 606, an activated ability)"),
        ["Services/AbilityActivator.cs"] = (1, "an activated ability"),
        ["Services/SpellCaster.cs"] = (1, "a spell"),
        ["Services/SpellCopier.cs"] = (2, "a copy of a spell (CR 707.10)"),
    };

    private static readonly Regex StackPush = new(@"\b_?[sS]tack\.Push\(", RegexOptions.Compiled);

    [Fact]
    public void EveryStackPush_IsAKnownSite()
    {
        var root = CoreRoot();
        var found = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith("bin/", StringComparison.Ordinal) && !rel.StartsWith("obj/", StringComparison.Ordinal))
            .Select(rel => (rel, n: File.ReadAllLines(Path.Combine(root, rel)).Count(l => StackPush.IsMatch(l) && !l.TrimStart().StartsWith("//", StringComparison.Ordinal))))
            .Where(x => x.n > 0)
            .ToDictionary(x => x.rel, x => x.n, StringComparer.Ordinal);

        found.Should().BeEquivalentTo(KnownPushSites.ToDictionary(k => k.Key, k => k.Value.Count),
            "a new way onto the stack must apply CR 603.3d to triggers (#4252) before it is listed");
    }

    [Fact]
    public void TheAsyncTriggerDrain_RemovesATriggerWithNoLegalTarget_BeforeItPushes()
    {
        var text = File.ReadAllText(Path.Combine(CoreRoot(), "Abilities", "TriggerManager.cs"));
        var start = text.IndexOf("PutPendingTriggersOnStackAsync(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var push = text.IndexOf("_stack.Push(ability);", start, StringComparison.Ordinal);
        var check = text.IndexOf("NoLegalChoice(ta.TargetRequests, legalCounts)", start, StringComparison.Ordinal);
        check.Should().BeGreaterThan(start, "the drain checks CR 603.3d").And.BeLessThan(push, "before the push");
    }

    private static string CoreRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj"))) dir = dir.Parent;
        var tests = dir?.FullName ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests.");
        return Path.Combine(Directory.GetParent(tests)!.FullName, "Majik.Core");
    }
}
