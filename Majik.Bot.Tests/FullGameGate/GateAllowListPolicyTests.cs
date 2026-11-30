using FluentAssertions;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4199 — the gate's rule for allow-list entries, for both lists: NEW fails
/// everywhere; GONE fails on main and, on a pull request, warns while its item
/// is open and fails once its item is closed.
/// </summary>
public sealed class GateAllowListPolicyTests
{
    private static readonly Func<int, bool?> Open = _ => true;
    private static readonly Func<int, bool?> Closed = _ => false;
    private static readonly Func<int, bool?> Unknown = _ => null;
    private static readonly Func<int, bool?> NeverAsked = n => throw new InvalidOperationException($"item #{n} looked up");

    private static readonly GoneEntry GoneNoChange = new("nochange", "NoChange|Cast|Spell Snare", 3899);
    private static readonly GoneEntry GoneSignature = new("signature", "ZoneIntegrity|Some Card|Exile+Graveyard", 3545);

    [Theory]
    [InlineData(GateMode.PullRequest)]
    [InlineData(GateMode.Strict)]
    public void ANewEntry_FailsInEveryMode(GateMode mode)
    {
        var verdict = GateAllowListPolicy.Judge(["nochange NoChange|Cast|Wild Nacatl", "signature Fault|X"], [], mode, NeverAsked);

        verdict.Failures.Should().HaveCount(2).And.OnlyContain(f => f.StartsWith("NEW "));
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithAnOpenItem_WarnsOnAPullRequest_ForBothLists()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange, GoneSignature], GateMode.PullRequest, Open);

        verdict.Failures.Should().BeEmpty("an open defect reached by other seeds today does not fail a pull request");
        verdict.Warnings.Should().HaveCount(2);
        verdict.Warnings.Should().Contain(w => w.Contains("Spell Snare") && w.Contains("#3899 is open"));
        verdict.Warnings.Should().Contain(w => w.Contains("Exile+Graveyard") && w.Contains("#3545 is open"));
    }

    [Fact]
    public void AGoneEntry_FailsOnMain_ForBothLists_WithoutLookingUpItems()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange, GoneSignature], GateMode.Strict, NeverAsked);

        verdict.Failures.Should().HaveCount(2).And.OnlyContain(f => f.StartsWith("GONE "),
            "on main a list entry that no longer occurs is removed or confirmed fixed, so the list does not rot");
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithAClosedItem_FailsOnAPullRequest()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange], GateMode.PullRequest, Closed);

        verdict.Failures.Should().ContainSingle().Which.Should().Contain("#3899 is closed");
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithNoItemOrAnUnreadableItem_WarnsOnAPullRequest()
    {
        var legitimateNoOp = new GoneEntry("nochange", "NoChange|Cast|Pyroclasm", null);
        var verdict = GateAllowListPolicy.Judge([], [legitimateNoOp, GoneNoChange], GateMode.PullRequest, Unknown);

        verdict.Failures.Should().BeEmpty();
        verdict.Warnings.Should().HaveCount(2);
        verdict.Warnings.Should().Contain(w => w.Contains("Pyroclasm") && w.Contains("no item"));
        verdict.Warnings.Should().Contain(w => w.Contains("Spell Snare") && w.Contains("state unknown"));
    }

    [Fact]
    public void NewAndGoneTogetherOnAPullRequest_FailOnTheNewOne_AndWarnOnTheGoneOne()
    {
        var verdict = GateAllowListPolicy.Judge(["nochange NoChange|Cast|Wild Nacatl"], [GoneNoChange], GateMode.PullRequest, Open);

        verdict.Failures.Should().ContainSingle().Which.Should().Contain("Wild Nacatl");
        verdict.Warnings.Should().ContainSingle().Which.Should().Contain("Spell Snare");
    }

    [Theory]
    [InlineData("pr", GateMode.PullRequest)]
    [InlineData("PR", GateMode.PullRequest)]
    [InlineData("strict", GateMode.Strict)]
    [InlineData("", GateMode.Strict)]
    [InlineData(null, GateMode.Strict)]
    public void TheMode_IsAPullRequestOnlyWhenCiSaysSo(string? value, GateMode expected) =>
        GateAllowListPolicy.ModeFrom(value).Should().Be(expected, "unset (main, a scheduled or local run) is strict");

    [Fact]
    public void Warnings_AreWrittenToTheStepSummaryAndTheAnnotationsFile()
    {
        var dir = Directory.CreateTempSubdirectory("majik-gate-");
        try
        {
            var summary = Path.Combine(dir.FullName, "summary.md");
            var annotations = Path.Combine(dir.FullName, "warnings.txt");
            GateAllowListPolicy.Publish(["GONE nochange NoChange|Cast|Spell Snare (#3899 is open): not reached"], summary, annotations);

            File.ReadAllText(summary).Should().Contain("Full-game gate").And.Contain("Spell Snare");
            File.ReadAllLines(annotations).Should().ContainSingle().Which.Should().Contain("Spell Snare");

            GateAllowListPolicy.Publish([], summary + ".none", annotations + ".none");
            File.Exists(summary + ".none").Should().BeFalse("no warnings, nothing written");
        }
        finally { dir.Delete(recursive: true); }
    }
}
