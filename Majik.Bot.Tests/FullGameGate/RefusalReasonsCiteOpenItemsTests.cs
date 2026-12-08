using FluentAssertions;
using Majik.Core.CardData;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4156 review — a refusal reason a player sees names the
/// item that tracks the gap. That item must be open: a closed item leaves the
/// player pointed at finished work. Runs in the full-game gate step, which
/// has the token to read item states (as the gate's allow-list lookup,
/// #4215). An item whose state cannot be read is a warning, not a failure.
/// </summary>
[Trait("Category", "FullGameGate")]
public class RefusalReasonsCiteOpenItemsTests
{
    private readonly ITestOutputHelper _output;

    public RefusalReasonsCiteOpenItemsTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void EveryCitedItem_IsOpen()
    {
        var cited = CardImplementation.CitedItems();
        cited.Should().NotBeEmpty();

        // One listing, not a request for each cited item (the token's hourly limit).
        GitHubIssueState.Shared.ReadOpenItems();
        var closed = new List<string>();
        var unknown = new List<int>();
        foreach (var (issue, where) in cited)
        {
            switch (GitHubIssueState.Shared.IsOpen(issue))
            {
                case false: closed.Add($"#{issue} ({where})"); break;
                case null: unknown.Add(issue); break;
            }
        }

        if (unknown.Count > 0)
        {
            var warning = $"Refusal reasons: could not read the state of {string.Join(", ", unknown.Select(n => $"#{n}"))}.";
            _output.WriteLine(warning);
            if (Environment.GetEnvironmentVariable(GateAllowListPolicy.WarningsFileVariable) is { Length: > 0 } path)
                File.AppendAllLines(path, new[] { warning });
        }
        closed.Should().BeEmpty("a refusal reason cites an open item; re-point it to the open item for its class");
    }
}
