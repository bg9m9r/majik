using System.Net;
using FluentAssertions;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4199 — the gate's rule for allow-list entries, for both lists: NEW fails;
/// GONE warns while its item is open and fails as stale once its item is closed,
/// locally and in CI alike (#5060). Main pushes write every GONE entry for the
/// rolling item.
/// </summary>
[Trait("Category", "Guard")]
public sealed class GateAllowListPolicyTests
{
    private static readonly Func<int, bool?> Open = _ => true;
    private static readonly Func<int, bool?> Closed = _ => false;
    private static readonly Func<int, bool?> Unknown = _ => null;
    private static readonly Func<int, bool?> NeverAsked = n => throw new InvalidOperationException($"item #{n} looked up");

    private static readonly GoneEntry GoneNoChange = new("nochange", "NoChange|Cast|Spell Snare", 3899);
    private static readonly GoneEntry GoneSignature = new("signature", "ZoneIntegrity|Some Card|Exile+Graveyard", 3545);

    [Fact]
    public void ANewEntry_Fails()
    {
        var verdict = GateAllowListPolicy.Judge(["nochange NoChange|Cast|Wild Nacatl", "signature Fault|X"], [], NeverAsked);

        verdict.Failures.Should().HaveCount(2).And.OnlyContain(f => f.StartsWith("NEW "));
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithAnOpenItem_Warns_ForBothLists()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange, GoneSignature], Open);

        verdict.Failures.Should().BeEmpty("an open defect reached by other seeds today does not fail the gate");
        verdict.Warnings.Should().HaveCount(2);
        verdict.Warnings.Should().Contain(w => w.Contains("Spell Snare") && w.Contains("#3899 is open"));
        verdict.Warnings.Should().Contain(w => w.Contains("Exile+Graveyard") && w.Contains("#3545 is open"));
    }

    [Fact]
    public void AGoneEntryWithAClosedItem_FailsAsStale_NotAsANewFault()
    {
        var verdict = GateAllowListPolicy.Judge([], [GoneNoChange], Closed);

        verdict.Failures.Should().ContainSingle().Which.Should()
            .StartWith("STALE ").And.Contain("#3899 is closed").And.Contain("not a new fault");
        verdict.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AGoneEntryWithNoItemOrAnUnreadableItem_Warns()
    {
        var legitimateNoOp = new GoneEntry("nochange", "NoChange|Cast|Pyroclasm", null);
        var verdict = GateAllowListPolicy.Judge([], [legitimateNoOp, GoneNoChange], Unknown);

        verdict.Failures.Should().BeEmpty();
        verdict.Warnings.Should().HaveCount(2);
        verdict.Warnings.Should().Contain(w => w.Contains("Pyroclasm") && w.Contains("no item"));
        verdict.Warnings.Should().Contain(w => w.Contains("Spell Snare") && w.Contains("state unknown"));
    }

    [Fact]
    public void NewAndGoneTogether_FailOnTheNewOne_AndWarnOnTheGoneOne()
    {
        var verdict = GateAllowListPolicy.Judge(["nochange NoChange|Cast|Wild Nacatl"], [GoneNoChange], Open);

        verdict.Failures.Should().ContainSingle().Which.Should().Contain("Wild Nacatl");
        verdict.Warnings.Should().ContainSingle().Which.Should().Contain("Spell Snare");
    }

    [Fact]
    public void AnUnreadableItem_FailsInCi_AndSaysWhy_ButAnEntryWithNoItemStillWarns()
    {
        var legitimateNoOp = new GoneEntry("nochange", "NoChange|Cast|Pyroclasm", null);
        var verdict = GateAllowListPolicy.Judge([], [legitimateNoOp, GoneNoChange], Unknown,
            unreadableFails: true, whyUnread: _ => "HTTP 502 Bad Gateway");

        verdict.Failures.Should().ContainSingle().Which.Should()
            .StartWith("UNREADABLE ").And.Contain("#3899").And.Contain("HTTP 502").And.Contain("not a new fault");
        verdict.Warnings.Should().ContainSingle().Which.Should().Contain("Pyroclasm");
    }

    /// <summary>GitHub, answering from a script: no test here uses the network.</summary>
    private sealed class FakeGitHub(Func<string, int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(answer(request.RequestUri.PathAndQuery, Asked.Count));
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static GitHubIssueState Reader(FakeGitHub github) => new(github, "owner/repo", token: null, attempts: 3, wait: _ => { });

    [Fact]
    public void AnItem_IsAskedForOnce()
    {
        var github = new FakeGitHub((_, _) => Json("{\"state\":\"closed\"}"));
        var states = Reader(github);

        states.IsOpen(7).Should().BeFalse();
        states.IsOpen(7).Should().BeFalse();

        github.Asked.Should().Equal("/repos/owner/repo/issues/7");
    }

    [Fact]
    public void ATransientFailure_IsRetried()
    {
        var github = new FakeGitHub((_, call) => call switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.BadGateway),
            2 => throw new HttpRequestException("connection reset"),
            _ => Json("{\"state\":\"open\"}"),
        });

        Reader(github).IsOpen(7).Should().BeTrue();
        github.Asked.Should().HaveCount(3);
    }

    [Fact]
    public void ALastingFailure_IsUnknownWithItsReason_AndNothingMoreIsAsked()
    {
        var github = new FakeGitHub((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var states = Reader(github);

        states.IsOpen(7).Should().BeNull();
        states.IsOpen(8).Should().BeNull();

        states.ProblemWith(8).Should().Contain("503");
        github.Asked.Should().HaveCount(3, "GitHub is unreachable: the second item is not tried");
    }

    [Fact]
    public void AMissingItem_IsNotRetried_AndDoesNotStopTheOthers()
    {
        var github = new FakeGitHub((path, _) => path.EndsWith("/7", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Json("{\"state\":\"open\"}"));
        var states = Reader(github);

        states.IsOpen(7).Should().BeNull();
        states.IsOpen(8).Should().BeTrue();

        states.ProblemWith(7).Should().Contain("404");
        github.Asked.Should().HaveCount(2);
    }

    [Fact]
    public void TheOpenListing_AnswersForTheItemsOnIt_AndOnlyTheOthersAreAskedFor()
    {
        var firstPage = "[" + string.Join(",", Enumerable.Range(1, 100).Select(n => $"{{\"number\":{n}}}")) + "]";
        var github = new FakeGitHub((path, _) => path.EndsWith("&page=1", StringComparison.Ordinal) ? Json(firstPage)
            : path.EndsWith("&page=2", StringComparison.Ordinal) ? Json("[{\"number\":101}]")
            : Json("{\"state\":\"closed\"}"));
        var states = Reader(github);

        states.ReadOpenItems();

        states.IsOpen(1).Should().BeTrue();
        states.IsOpen(101).Should().BeTrue();
        states.IsOpen(200).Should().BeFalse();
        github.Asked.Should().HaveCount(3, "two pages, then the one item not listed");
    }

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
