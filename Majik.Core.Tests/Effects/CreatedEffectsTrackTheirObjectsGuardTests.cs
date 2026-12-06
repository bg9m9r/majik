using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #3928 — CR 400.7 / 611.2c: an effect a resolving spell or ability creates
/// for particular objects applies to them as the objects they are; a zone
/// change makes a new object it does not apply to. The layer service enforces
/// this centrally (<c>ContinuousEffect.IsLive</c>, <c>TrackedObjectGone</c>)
/// for the objects each class declares with <c>Tracks</c> /
/// <c>TracksNextBattlefieldIncarnation</c>. Every direct
/// <c>ContinuousEffect</c> subclass declares what it tracks, or is listed here
/// with why it tracks nothing. (<c>StaticAbilityEffect</c> subclasses follow
/// their source instead, CR 611.3; those with an "until end of turn" option
/// track their object when created that way.)
/// </summary>
public sealed class CreatedEffectsTrackTheirObjectsGuardTests
{
    private static readonly Dictionary<string, string> TracksNothing = new()
    {
        ["UntilNextTurnTeardownEffect"] = "a duration with a teardown (a player's cast restriction, a flash permission), changes no object",
        ["StaticAbilityEffect"] = "the base of static abilities' effects (CR 611.3), which follow their source",
        ["AshiokSearchRestrictionEffect"] = "applies to players, not to an object",
        ["LeoninArbiterSearchRestrictionEffect"] = "applies to players, not to an object",
        ["PlayerHexproofUntilEndOfTurnEffect"] = "applies to a player, not to an object",
        ["EmblemAnthemEffect"] = "an emblem's static anthem: applies to whatever matches, emblems never change zones",
        ["WhileAttackingPumpEffect"] = "a static condition read each time, built with its card",
        ["WhileControllersTurnKeywordStaticEffect"] = "a static condition read each time, built with its card",
        ["WhileControllersTurnPumpEffect"] = "a static condition read each time, built with its card",
    };

    private static readonly Regex Subclass = new(@"class\s+(\w+)\s*(?:\([^)]*\))?\s*:\s*ContinuousEffect\b");
    private static readonly Regex NextClass = new(@"\n\s*(?:public |internal |private |file )?(?:sealed |abstract |static )*class\s");

    [Fact]
    public void EveryCreatedEffect_DeclaresTheObjectsItTracks()
    {
        var root = RepoRoot();
        var untracked = new List<string>();
        var total = 0;
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Majik.Core"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
            var text = File.ReadAllText(path);
            foreach (Match m in Subclass.Matches(text))
            {
                total++;
                var rest = text[m.Index..];
                var next = NextClass.Match(rest, m.Length);
                var body = next.Success ? rest[..next.Index] : rest;
                if (body.Contains("Tracks(") || body.Contains("TracksNextBattlefieldIncarnation(")) continue;
                untracked.Add(m.Groups[1].Value);
            }
        }

        total.Should().BeGreaterThan(60, "the scan finds the effect classes");
        untracked.Should().BeEquivalentTo(TracksNothing.Keys,
            "a created effect declares the objects it applies to (CR 400.7, 611.2c), or is listed with why it tracks none");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
