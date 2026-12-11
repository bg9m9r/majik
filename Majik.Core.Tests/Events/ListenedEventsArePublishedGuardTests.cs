using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Events;

/// <summary>
/// #3953 — an ability or a subscriber that listens for an event nothing
/// publishes never happens in a game, and its unit test, which publishes the
/// event itself, passes all the same. About twenty "whenever you attack" and
/// "becomes blocked" abilities were in that state while only a combat manager
/// no game built published <c>AttackersDeclaredEvent</c> and
/// <c>BlockersDeclaredEvent</c>. Every event the engine's code listens for is
/// constructed somewhere in the engine's code.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ListenedEventsArePublishedGuardTests
{
    /// <summary>Type parameters and the base type, which are not one event.</summary>
    private static readonly string[] NotOneEvent = ["TEvent", "GameEvent"];

    [Fact]
    public void EveryEventTheEngineListensFor_IsPublishedByTheEngine()
    {
        var root = RepoRoot();
        var code = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(f => !InBuildOutput(Path.GetRelativePath(root, f)))
            .Select(f => (File: Path.GetRelativePath(root, f).Replace('\\', '/'), Code: WithoutLineComments(File.ReadAllText(f))))
            .ToList();
        // A listener names its event as a type argument (EventTriggerCondition<T>,
        // Subscribe<T>) or, in a hand-written ITriggerCondition, by type test
        // (typeof(T), `case T`, `is T`: Smuggler's Copter's attack-or-block).
        var listens = new Regex(
            @"(?:\b(?:EventTriggerCondition|Subscribe)<\s*|\btypeof\(\s*|\bcase\s+|\bis\s+(?:not\s+)?)(?:[\w.]+\.)?(\w+Event)\b");
        var listened = code
            .SelectMany(c => listens.Matches(c.Code).Select(m => (Event: m.Groups[1].Value, c.File)))
            .Where(l => !NotOneEvent.Contains(l.Event, StringComparer.Ordinal))
            // An interface (IReplaceableEvent) is a kind of event, not one.
            .Where(l => !Regex.IsMatch(l.Event, "^I[A-Z]"))
            .GroupBy(l => l.Event, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(l => l.File).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList());
        var all = string.Join("\n", code.Select(c => c.Code));

        var neverPublished = listened
            .Where(l => !Regex.IsMatch(all, @"\bnew\s+(?:[\w.]+\.)?" + Regex.Escape(l.Key) + @"\s*[({]"))
            .Select(l => $"{l.Key}: {string.Join(", ", l.Value.Take(3))}{(l.Value.Count > 3 ? $" and {l.Value.Count - 3} more" : "")}")
            .OrderBy(l => l, StringComparer.Ordinal)
            .ToList();

        listened.Should().ContainKeys("AttackersDeclaredEvent", "BlockersDeclaredEvent", "CreatureBlocksEvent");
        neverPublished.Should().BeEmpty(
            "an event nothing in the engine constructs is never published in a game, so what listens for it never happens: " +
            "publish it from the flow that performs the action, or listen for an event that is published");
    }

    private static string WithoutLineComments(string source) =>
        Regex.Replace(source, @"//[^\n]*", "");

    private static bool InBuildOutput(string relative)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => p is "bin" or "obj");
    }

    private static string RepoRoot([CallerFilePath] string here = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test source");
    }
}
