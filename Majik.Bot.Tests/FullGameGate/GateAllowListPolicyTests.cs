using FluentAssertions;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4199 — the gate's rule for allow-list entries, for both lists: NEW fails
/// everywhere; GONE fails in a local or verifier run and, in CI (pull requests,
/// the merge queue, main pushes), warns while its item is open and fails once
/// its item is closed. Main pushes write every GONE entry for the rolling item.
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
    [InlineData(GateMode.Ci)]
    [InlineData(GateMode.Strict)]
    public void ANewEntry_FailsInEveryMode(GateMode mode)
    {
        var verdict = GateAllowListPolicy.Judge(["nochange NoChange|Cast|Wild Nacatl", "signature Fault|X"], [], mode, NeverAsked);

        verdict.Failures.Should().HaveCount(2).And.OnlyContain(f => f.StartsWith("NEW "));
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithAnOpenItem_WarnsInCi_ForBothLists()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange, GoneSignature], GateMode.Ci, Open);

        verdict.Failures.Should().BeEmpty("an open defect reached by other seeds today does not fail CI");
        verdict.Warnings.Should().HaveCount(2);
        verdict.Warnings.Should().Contain(w => w.Contains("Spell Snare") && w.Contains("#3899 is open"));
        verdict.Warnings.Should().Contain(w => w.Contains("Exile+Graveyard") && w.Contains("#3545 is open"));
    }

    [Fact]
    public void AGoneEntry_FailsInALocalRun_ForBothLists_WithoutLookingUpItems()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange, GoneSignature], GateMode.Strict, NeverAsked);

        verdict.Failures.Should().HaveCount(2).And.OnlyContain(f => f.StartsWith("GONE "),
            "whoever runs the gate locally sees an entry that no longer occurs");
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithAClosedItem_FailsInCi()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange], GateMode.Ci, Closed);

        verdict.Failures.Should().ContainSingle().Which.Should().Contain("#3899 is closed");
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithNoItemOrAnUnreadableItem_WarnsInCi()
    {
        var legitimateNoOp = new GoneEntry("nochange", "NoChange|Cast|Pyroclasm", null);
        var verdict = GateAllowListPolicy.Judge([], [legitimateNoOp, GoneNoChange], GateMode.Ci, Unknown);

        verdict.Failures.Should().BeEmpty();
        verdict.Warnings.Should().HaveCount(2);
        verdict.Warnings.Should().Contain(w => w.Contains("Pyroclasm") && w.Contains("no item"));
        verdict.Warnings.Should().Contain(w => w.Contains("Spell Snare") && w.Contains("state unknown"));
    }

    [Fact]
    public void NewAndGoneTogetherInCi_FailOnTheNewOne_AndWarnOnTheGoneOne()
    {
        var verdict = GateAllowListPolicy.Judge(["nochange NoChange|Cast|Wild Nacatl"], [GoneNoChange], GateMode.Ci, Open);

        verdict.Failures.Should().ContainSingle().Which.Should().Contain("Wild Nacatl");
        verdict.Warnings.Should().ContainSingle().Which.Should().Contain("Spell Snare");
    }

    [Theory]
    [InlineData("ci", GateMode.Ci)]
    [InlineData("pr", GateMode.Ci)]
    [InlineData("PR", GateMode.Ci)]
    [InlineData("strict", GateMode.Strict)]
    [InlineData("", GateMode.Strict)]
    [InlineData(null, GateMode.Strict)]
    public void TheMode_IsCiOnlyWhenCiSaysSo(string? value, GateMode expected) =>
        GateAllowListPolicy.ModeFrom(value).Should().Be(expected, "unset (a local or verifier run) is strict");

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

    [Fact]
    public void EveryGoneEntry_IsWrittenForTheRollingItem_AndAnEmptyFileWhenNoneIsGone()
    {
        var dir = Directory.CreateTempSubdirectory("majik-gate-");
        try
        {
            var gone = Path.Combine(dir.FullName, "gone.txt");
            GateAllowListPolicy.WriteGone([GoneSignature, GoneNoChange, new GoneEntry("nochange", "NoChange|Cast|Pyroclasm", null)], gone);
            File.ReadAllLines(gone).Should().Equal(
                "nochange | NoChange|Cast|Pyroclasm | no item",
                "nochange | NoChange|Cast|Spell Snare | #3899",
                "signature | ZoneIntegrity|Some Card|Exile+Graveyard | #3545");

            GateAllowListPolicy.WriteGone([], gone);
            File.Exists(gone).Should().BeTrue("an empty file tells the job to close the rolling item");
            File.ReadAllText(gone).Should().BeEmpty();

            GateAllowListPolicy.WriteGone([GoneNoChange], null); // no path: nothing written, no error
        }
        finally { dir.Delete(recursive: true); }
    }
}
