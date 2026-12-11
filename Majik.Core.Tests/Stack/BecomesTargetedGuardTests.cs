using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.StackObjects;

/// <summary>
/// #5300 — CR 601.2c, 603.3d, 707.10, 115.7: an object or player becomes a
/// target of a spell or ability once, as that spell or ability is put on the
/// stack with it as a target, or when its targets are changed to it. Ward
/// (CR 702.21a) and every "becomes the target of" trigger (CR 603.2e) read that
/// one announcement, <c>TargetsChosenEvent</c>, which only
/// <c>OntoTheStack</c> makes. <c>Stack.Push</c> is banned outside
/// <c>OntoTheStack.Put</c> (CountedBans.Stack.txt), so every way onto the stack announces.
/// <para>This guard fails on a second maker of the event (a per-path copy of the
/// announcement), and on a new place that writes a stack object's targets: a new
/// way to choose or change targets is listed here only once it is shown to reach
/// <c>OntoTheStack</c> (put on the stack after it, or announced as a change).</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class BecomesTargetedGuardTests
{
    private static readonly string[] Assemblies = ["Majik.Core", "Majik.Core.Api", "Majik.Bot"];

    private static readonly Regex MakesTheEvent = new(@"\bnew\s+(\w+\.)*TargetsChosenEvent\s*\(", RegexOptions.Compiled);

    /// <summary>What writes the targets of a spell or ability: setting its chosen
    /// targets, a cast's, a copy's, a redirect's, or the list itself. A redirect
    /// through <c>Spell.TryRedirectTarget</c> is <c>RedirectTarget</c>'s.</summary>
    private static readonly Regex WritesTargets = new(
        @"(?<!Try)\b(SetChosenTargets|SetCastTargets|SetCopyTargetSlots|CopyTargetsFrom|KeepTargetsOf|RedirectTarget|TryReplaceHeldTarget)\("
        + @"|\bAnnouncedTargets\s*=[^=>]"
        + @"|\bChosenTargets(\[[^\]]*\]\s*=[^=]|\.(Add|Clear|Insert|Remove|RemoveAt)\()",
        RegexOptions.Compiled);

    /// <summary>Every file that writes a stack object's targets, with how many
    /// times and why the targets it writes are announced. Paths are relative to
    /// the assembly folder.</summary>
    private static readonly Dictionary<string, (int Count, string Why)> TargetWriters = new(StringComparer.Ordinal)
    {
        ["Majik.Core/Spells/Spell.cs"] = (9, "the spell's own setters; RedirectTarget, the one target change, announces through OntoTheStack.TargetsChanged (CR 115.7)"),
        ["Majik.Core/Abilities/ActivatedAbility.cs"] = (3, "the ability's own setters"),
        ["Majik.Core/Stack/OntoTheStack.cs"] = (2, "a copy's replacement is chosen before Put; an existing activation's change is announced by TargetsChanged"),
        ["Majik.Core/Abilities/TriggeredAbility.cs"] = (1, "the ability's own setter"),
        ["Majik.Core/Game/Activating/Activatable.cs"] = (3, "the activation's targets, set before BecomeActivated puts the ability on through OntoTheStack.Put (CR 602.2b)"),
        ["Majik.Core/Game/Casting/BecomeCast.cs"] = (1, "the cast's targets, set before it puts the spell on through OntoTheStack.Put (CR 601.2c)"),
        ["Majik.Core/Abilities/TriggerManager.cs"] = (1, "the async drain's chosen targets, set before OntoTheStack.Put (CR 603.3d)"),
        ["Majik.Core/Services/SpellCopier.cs"] = (2, "a copy's targets, kept or new, set before OntoTheStack.Put (CR 707.10, 707.10c)"),
        ["Majik.Core/Abilities/ReflexiveTrigger.cs"] = (1, "a reflexive trigger in a game with no trigger manager resolves at once and is never on the stack; in a game it is queued for the drain"),
    };

    [Fact]
    public void OnlyOntoTheStack_MakesTheTargetsChosenEvent()
    {
        Count(MakesTheEvent).Should().BeEquivalentTo(
            new Dictionary<string, int> { ["Majik.Core/Stack/OntoTheStack.cs"] = 1 },
            "targets become targeted through one announcement (#5300): put the object on with OntoTheStack.Put, "
            + "or announce a change of its targets with OntoTheStack.TargetsChanged");
    }

    [Fact]
    public void EveryWriterOfAStackObjectsTargets_IsKnown()
    {
        Count(WritesTargets).Should().BeEquivalentTo(
            TargetWriters.ToDictionary(k => k.Key, k => k.Value.Count),
            "a new way to choose or change targets must reach OntoTheStack, so that its targets become targeted "
            + "(ward, \"becomes the target of\"; #5300), before it is listed here");
    }

    private static Dictionary<string, int> Count(Regex pattern)
    {
        var repo = RepoRoot();
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var assembly in Assemblies)
        {
            var root = Path.Combine(repo, assembly);
            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(repo, file).Replace('\\', '/');
                if (rel.Contains("/bin/", StringComparison.Ordinal) || rel.Contains("/obj/", StringComparison.Ordinal)) continue;
                var n = File.ReadLines(file).Count(l =>
                {
                    var trimmed = l.TrimStart();
                    return !trimmed.StartsWith("//", StringComparison.Ordinal) && !trimmed.StartsWith('*') && pattern.IsMatch(l);
                });
                if (n > 0) found[rel] = n;
            }
        }
        return found;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj"))) dir = dir.Parent;
        var tests = dir?.FullName ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests.");
        return Directory.GetParent(tests)!.FullName;
    }
}
