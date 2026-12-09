using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3880 — "a chosen player picks cards for another player" (Tasigur, the
/// Golden Fang; Gifts Ungiven; CR 113.3) goes through the one step,
/// <c>PickForAnotherPlayer.PickAsync</c>, whose request tells a bot the pick is
/// made for someone else. A card definition that asks another player's seat
/// for a card pick itself (a prompt meant for choosing for yourself, so a bot
/// hands over its best card) fails this test: through the decisions channel
/// (#5172) or with an agent it fetched.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PickForAnotherPlayerGuardTests
{
    /// <summary>The card-pick prompts.</summary>
    private const string PickPrompt = "ChooseFromPileAsync|ChooseFromRevealedAsync|ChooseLibraryPickAsync";

    /// <summary>An agent fetched for a player: <c>agent = ... AgentRegistry.Get(who)</c>.</summary>
    private static readonly Regex AgentFetch = new(@"(\w+)\s*=\s*[^;]*?AgentRegistry\.Get\((\w+)\)");

    /// <summary>An agent fetched and asked for a pick in one expression.</summary>
    private static readonly Regex InlineFetchAndPick = new(@"AgentRegistry\.Get\((\w+)\)\s*[?!]?\s*\.\s*(?:" + PickPrompt + ")");

    /// <summary>The same picks as questions on the decisions channel
    /// (<c>EffectQuestions</c>), which name the player asked first.</summary>
    private const string PickQuestion = "MayFromPileAsync|FromPileAsync|FromRevealedAsync|SearchLibraryAsync|FromLookedAtAsync";

    /// <summary>A pick asked through the channel, or built as its record: the
    /// player asked is the first argument. <c>EffectQuestions.X(agent, who</c>
    /// names the agent first and the player second.</summary>
    private static readonly Regex ChannelPick = new(
        @"(?:(?<!EffectQuestions\s*)\.\s*(?:" + PickQuestion + @")\(\s*" +
        @"|EffectQuestions\s*\.\s*(?:" + PickQuestion + @")\(\s*[^,()]+(?:\([^()]*\))?,\s*" +
        @"|new\s+ChooseOne<ICard>\(\s*)(\w+)\s*,");

    /// <summary>Names that hold the acting player: the controller, caster or
    /// owner asking its own seat.</summary>
    private static readonly Regex ActingPlayer = new(
        "^(?:controller|caster|owner|player|p|pl|you|self|searcher|ctrl|surveiller|revealer|explorerController|triggerController|landController|rifController|Player)$");

    /// <summary>Shrink-only: definitions that still ask another player's seat
    /// for a pick themselves. Each moves onto the step under #3880.</summary>
    private static readonly HashSet<string> NotYetOnTheStep = new(StringComparer.Ordinal)
    {
        // The opponent separates the revealed cards into two piles (CR 700.3),
        // asking their own seat one card at a time.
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
            // The channel itself and its shared wordings: no card definition.
            if (rel.StartsWith("Majik.Core/Decisions/", StringComparison.Ordinal)) continue;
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
    [InlineData("var pick = await ctx.Decisions\n    .MayFromPileAsync(opponent, cards, label, BotIntent.Removal);")]
    [InlineData("var pick = await PlayerDecisions.Of(victim).FromRevealedAsync(victim, view, all, eligible, false, label);")]
    [InlineData("var pick = await EffectQuestions.FromPileAsync(agent, opponent, cards, label, intent, false, ct);")]
    [InlineData("var d = new ChooseOne<ICard>(targetOpponent, cx, cards);")]
    [InlineData("var c = await ctx.Decisions.SearchLibraryAsync(opponent, ctx.Game, cards, label, ctx.Ct);")]
    [InlineData("var c = await EffectQuestions.SearchLibraryAsync(agent, targetOpponent, ctx.Game, cards, label, ctx.Ct);")]
    [InlineData("var c = await EffectQuestions.FromLookedAtAsync(AgentDecisions.Of(agent), opponent, ctx.Game, cards, cards, label);")]
    public void TheCheck_CatchesAPickAskedOfAnotherSeat(string code) =>
        Offends(code).Should().BeTrue();

    [Fact]
    public void TheCheck_AllowsAPlayersOwnPick() =>
        Offends("var agent = AgentRegistry.Get(controller);\nvar pick = await agent.ChooseFromPileAsync(controller, cards, label, intent);")
            .Should().BeFalse();

    [Theory]
    [InlineData("var pick = await ctx.Decisions.FromPileAsync(controller, cards, label, intent);")]
    [InlineData("var pick = await EffectQuestions.FromRevealedAsync(agent, controller, view, all, eligible, true, label, ct);")]
    public void TheCheck_AllowsAPlayersOwnPickThroughTheChannel(string code) =>
        Offends(code).Should().BeFalse();

    private static bool Offends(string code)
    {
        foreach (Match m in ChannelPick.Matches(code))
            if (!ActingPlayer.IsMatch(m.Groups[1].Value)) return true;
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
