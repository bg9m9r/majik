using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3880 — "a chosen player picks cards for another player" (Tasigur, the
/// Golden Fang; Gifts Ungiven; CR 113.3) goes through the one step,
/// <c>PickForAnotherPlayer.PickAsync</c>, whose request tells a bot the pick is
/// made for someone else. A card definition that fetches another player's
/// agent itself and asks it for a card pick (a prompt meant for choosing for
/// yourself, so a bot hands over its best card) fails this test.
/// </summary>
public sealed class PickForAnotherPlayerGuardTests
{
    /// <summary>The card-pick prompts.</summary>
    private const string PickPrompt = "ChooseFromPileAsync|ChooseFromRevealedAsync|ChooseLibraryPickAsync";

    /// <summary>An agent fetched for a player: <c>agent = ... AgentRegistry.Get(who)</c>.</summary>
    private static readonly Regex AgentFetch = new(@"(\w+)\s*=\s*[^;]*?AgentRegistry\.Get\((\w+)\)");

    /// <summary>An agent fetched and asked for a pick in one expression.</summary>
    private static readonly Regex InlineFetchAndPick = new(@"AgentRegistry\.Get\((\w+)\)\s*[?!]?\s*\.\s*(?:" + PickPrompt + ")");

    /// <summary>A pick asked as a decision (#4613): the first argument is who
    /// is asked, or the second where the agent is passed in the first.</summary>
    private static readonly Regex NativePick = new(
        @"(?<!EffectQuestions)\.\s*LibraryPickAsync\(\s*(\w+)\s*,|EffectQuestions\s*\.\s*LibraryPickAsync\(\s*\w+\s*,\s*(\w+)\s*,");

    /// <summary>Names that hold the acting player: the controller, caster or
    /// owner asking its own seat.</summary>
    private static readonly Regex ActingPlayer = new(
        "^(?:controller|caster|owner|player|p|pl|you|self|searcher|ctrl|surveiller|explorerController|triggerController|landController|rifController|Player)$");

    /// <summary>Shrink-only: definitions that still ask another player's seat
    /// for a pick themselves. Each moves onto the step under #3880.</summary>
    private static readonly HashSet<string> NotYetOnTheStep = new(StringComparer.Ordinal)
    {
        // The opponent separates the revealed cards into two piles (CR 700.4).
        "Majik.Core/CardData/Factories/FactOrFictionFactory.cs",
    };

    [Fact]
    public void NoDefinition_AsksAnotherPlayersSeatForAPickItself()
    {
        var root = RepoRoot();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Majik.Core"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
            if (rel.EndsWith("/PickForAnotherPlayer.cs", StringComparison.Ordinal)) continue;
            var code = StripComments(File.ReadAllText(path));
            if (Offends(code)) found.Add(rel);
        }

        found.Except(NotYetOnTheStep).Should().BeEmpty(
            "a pick made for another player goes through PickForAnotherPlayer.PickAsync (#3880), not the chooser's own-choice prompt");
        NotYetOnTheStep.Except(found).Should().BeEmpty(
            "the list is shrink-only: remove an entry once its definition is on the step");
    }

    [Theory]
    [InlineData("var agent = AgentRegistry.Get(opponent);\nvar pick = await agent.ChooseFromRevealedAsync(ctx, all, eligible, false, label);")]
    [InlineData("var a = ctx.Agent ?? Majik.Core.Players.Agents.AgentRegistry.Get(targetOpponent);\nvar c = a?.ChooseFromPileAsync(targetOpponent, cards, label, BotIntent.Removal);")]
    [InlineData("var c = await AgentRegistry.Get(opp)!.ChooseLibraryPickAsync(null, cards, label);")]
    [InlineData("var c = await ctx.Decisions.LibraryPickAsync(opponent, ctx.Game, cards, label, ctx.Ct);")]
    [InlineData("var c = await PlayerDecisions.Of(opp).LibraryPickAsync(\n    opp, null, cards, label);")]
    [InlineData("var c = await EffectQuestions.LibraryPickAsync(agent, targetOpponent, ctx.Game, cards, label, ctx.Ct);")]
    public void TheCheck_CatchesAPickAskedOfAnotherSeat(string code) =>
        Offends(code).Should().BeTrue();

    [Fact]
    public void TheCheck_AllowsAPlayersOwnPick() =>
        Offends("var agent = AgentRegistry.Get(controller);\nvar pick = await agent.ChooseFromPileAsync(controller, cards, label, intent);")
            .Should().BeFalse();

    [Theory]
    [InlineData("var c = await ctx.Decisions.LibraryPickAsync(controller, ctx.Game, cards, label, ctx.Ct);")]
    [InlineData("var c = await EffectQuestions.LibraryPickAsync(agent, searcher, ctx.Game, cards, label, ctx.Ct);")]
    public void TheCheck_AllowsAPlayersOwnDecision(string code) =>
        Offends(code).Should().BeFalse();

    private static bool Offends(string code)
    {
        foreach (Match m in NativePick.Matches(code))
        {
            var who = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            // A declaration of the question itself names a type, not a player.
            if (who is not "this" and not "IPlayerAgent" && !ActingPlayer.IsMatch(who)) return true;
        }
        foreach (Match m in InlineFetchAndPick.Matches(code))
            if (!ActingPlayer.IsMatch(m.Groups[1].Value)) return true;
        foreach (Match m in AgentFetch.Matches(code))
        {
            var (agent, who) = (m.Groups[1].Value, m.Groups[2].Value);
            if (ActingPlayer.IsMatch(who)) continue;
            if (Regex.IsMatch(code, $@"\b{Regex.Escape(agent)}\s*[?!]?\s*\.\s*(?:{PickPrompt})")) return true;
        }
        return false;
    }

    private static string StripComments(string code) =>
        Regex.Replace(code, @"/\*.*?\*/|//[^\n]*", "", RegexOptions.Singleline);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
