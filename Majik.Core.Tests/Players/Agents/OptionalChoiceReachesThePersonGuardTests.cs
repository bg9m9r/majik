using FluentAssertions;
using Majik.Core.Decisions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>
/// #4134 — a player's own optional ("you may") choice is theirs (CR 117.x,
/// 603.5, 605.1). The intent-only
/// <c>IPlayerAgent.ChooseYesNoAsync(question, intent, ct)</c> is a bot's
/// answer: it carries no source card, and agents that did not override it
/// answered it by the intent heuristic, so a person was never asked (Leyline
/// of the Guildpact began on the battlefield, Sanctum of Ugin was sacrificed,
/// dredge replaced draws, all unasked). Engine code asks a "you may" through
/// <c>ChooseOptionalAsync(question, intent, sourceCardName, ct)</c>, which a
/// person's seat answers by a prompt and a bot by its heuristic.
///
/// <para>The scan: no invocation of the intent-only overload (two arguments,
/// or a second argument that is a <c>BotIntent</c>) in engine, API, server or
/// bot code, outside the agents themselves (an agent may call its own
/// answer). The list of allowed files is closed: there is no known list.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class OptionalChoiceReachesThePersonGuardTests
{
    private static readonly string[] ScannedProjects = ["Majik.Core", "Majik.Core.Api", "Majik.Server"];

    /// <summary>The agents: the only code that may call a bot's intent-only
    /// answer (its own, from its declarative <c>ChooseAsync</c>).</summary>
    private static bool IsAgentFile(string relative)
    {
        var p = relative.Replace('\\', '/');
        return p.StartsWith("Majik.Core/Players/Agents/", StringComparison.Ordinal)
            || p == "Majik.Core.Api/RemoteAgent.cs"
            // #4609 — the adapter that hands an agent the call made of its
            // front on the decisions channel (ChannelAgent). It asks nothing
            // itself: whoever made that call is scanned where they made it.
            || p == "Majik.Core/Decisions/AgentDecider.cs"
            || p.StartsWith("Majik.Core.Api/BotReplay/", StringComparison.Ordinal);
    }

    internal sealed record Site(string File, int Line, string Call);

    internal static IEnumerable<Site> Scan(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = inv.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax b => b.Name.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => "",
            };
            if (name != "ChooseYesNoAsync") continue;
            var args = inv.ArgumentList.Arguments;
            var intentOnly = args.Count == 2
                || (args.Count >= 2 && IsIntent(args[1]));
            if (!intentOnly) continue;
            yield return new Site(file, inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1, inv.ToString());
        }
    }

    private static bool IsIntent(ArgumentSyntax arg)
        => arg.NameColon?.Name.Identifier.ValueText == "intent"
            || arg.Expression.ToString().Contains("Intent", StringComparison.OrdinalIgnoreCase);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    internal static List<Site> ScanRepo()
    {
        var repo = RepoRoot();
        var sep = Path.DirectorySeparatorChar;
        return ScannedProjects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(repo, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .Select(f => (Full: f, Relative: Path.GetRelativePath(repo, f)))
            .Where(f => !IsAgentFile(f.Relative))
            .SelectMany(f => Scan(File.ReadAllText(f.Full), f.Relative.Replace('\\', '/')))
            .ToList();
    }

    [Fact]
    public void EngineCode_NeverAnswersAPlayersOptionalChoiceWithABotsHeuristic()
    {
        var sites = ScanRepo();
        sites.Should().BeEmpty(
            "a \"you may\" is asked with ChooseOptionalAsync(question, intent, sourceCardName), "
            + "which reaches a person's seat; the intent-only ChooseYesNoAsync is a bot's answer (#4134). Found:\n"
            + string.Join("\n", sites.Select(s => $"{s.File}:{s.Line} {s.Call}")));
    }

    /// <summary>
    /// #4979 — a "you may" asked natively is a <see cref="YesNo"/> the adapter
    /// routes by its reason: never to the intent-only answer, and a plain "may"
    /// to <c>ChooseOptionalAsync</c>. Only the adapter's own files name that
    /// method for a call made of it.
    /// </summary>
    [Fact]
    public void ANativeYesNo_NeverReachesABotsHeuristic()
    {
        using var game = new Majik.TestSupport.TestGame();
        foreach (var reason in Enum.GetValues<DecisionReason>())
        {
            var asked = new YesNo(game.Alice, new DecisionContext(reason));
            AgentDecider.RouteOf(asked).Should().NotBe(PromptMethod.ChooseYesNoByIntent, $"{reason}");
        }
        AgentDecider.RouteOf(new YesNo(game.Alice, new DecisionContext(DecisionReason.May)))
            .Should().Be(PromptMethod.ChooseOptional);

        var repo = RepoRoot();
        var sep = Path.DirectorySeparatorChar;
        ScannedProjects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(repo, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .Select(f => (Full: f, Relative: Path.GetRelativePath(repo, f).Replace('\\', '/')))
            .Where(f => f.Relative is not ("Majik.Core/Decisions/AgentDecider.cs" or "Majik.Core/Decisions/ChannelAgent.cs"))
            .Where(f => NamesTheIntentOnlyRoute(File.ReadAllText(f.Full)))
            .Should().BeEmpty("a decision sent to that method with Via would reach a bot's heuristic (#4134)");
    }

    private static bool NamesTheIntentOnlyRoute(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Any(m => m.Name.Identifier.ValueText == "ChooseYesNoByIntent"
                && m.Expression.ToString().EndsWith("PromptMethod", StringComparison.Ordinal));

    [Theory]
    [InlineData("var d = new YesNo(p, cx) { Via = PromptMethod.ChooseYesNoByIntent };", true)]
    [InlineData("var d = new YesNo(p, cx) { Via = Majik.Core.Decisions.PromptMethod.ChooseYesNoByIntent };", true)]
    [InlineData("var d = new YesNo(p, cx);", false)]
    public void TheRouteScan_FindsAPlantedViolation(string statement, bool found) =>
        NamesTheIntentOnlyRoute($"class C {{ void M() {{ {statement} }} }}").Should().Be(found);

    /// <summary>
    /// The class behind Vexing Devil and Browbeat (review of #4190): an agent
    /// taken as <c>ctx.Agent ?? AgentRegistry.Get(p)</c> is the resolving
    /// controller's agent whenever <c>ctx.Agent</c> is set, so another
    /// player's choice ("any opponent may", "its owner puts", a search by the
    /// target's controller) went to the controller's seat. Engine code takes
    /// the chooser's agent with <c>ResolutionContext.AgentFor(chooser)</c>, in
    /// every file (#4195 widened the scan from the files that ask a "you may").
    /// </summary>
    internal static IEnumerable<Site> ScanResolvingAgentFallback(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var coalesce in root.DescendantNodes().OfType<BinaryExpressionSyntax>()
                     .Where(b => b.IsKind(SyntaxKind.CoalesceExpression)))
        {
            if (coalesce.Left is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Agent" }) continue;
            if (!coalesce.Right.ToString().Contains("AgentRegistry.Get", StringComparison.Ordinal)) continue;
            yield return new Site(file, coalesce.GetLocation().GetLineSpan().StartLinePosition.Line + 1, coalesce.ToString());
        }
    }

    [Fact]
    public void AnOptionalChoice_IsAskedOfTheChoosingPlayersSeat()
    {
        var repo = RepoRoot();
        var sep = Path.DirectorySeparatorChar;
        var sites = ScannedProjects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(repo, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .Select(f => (Full: f, Relative: Path.GetRelativePath(repo, f).Replace('\\', '/')))
            .Where(f => !IsAgentFile(f.Relative))
            .SelectMany(f => ScanResolvingAgentFallback(File.ReadAllText(f.Full), f.Relative))
            .ToList();
        sites.Should().BeEmpty(
            "a \"you may\" is asked of the choosing player's seat: ResolutionContext.AgentFor(chooser), "
            + "not the resolving controller's ctx.Agent (CR 101.4, 113.3). Found:\n"
            + string.Join("\n", sites.Select(s => $"{s.File}:{s.Line} {s.Call}")));
    }

    [Theory]
    [InlineData("var a = ctx.Agent ?? AgentRegistry.Get(opp);", 1)]
    [InlineData("var a = fxCtx.Agent\n ?? Majik.Core.Players.Agents.AgentRegistry.Get(controller);", 1)]
    [InlineData("var a = ctx.Agent ?? agent ?? AgentRegistry.Get(controller);", 1)]
    [InlineData("var a = ctx.AgentFor(opp);", 0)]
    [InlineData("var a = AgentRegistry.Get(opp);", 0)]
    public void TheSeatScan_FindsTheResolvingAgentFallback(string statement, int expected)
    {
        var source = $"class C {{ async void M() {{ {statement} await a.ChooseAsync(g, r); }} }}";
        ScanResolvingAgentFallback(source, "C.cs").Should().HaveCount(expected);
    }

    [Theory]
    [InlineData("agent.ChooseYesNoAsync(\"Sacrifice it?\", BotIntent.Tutor)", 1)]
    [InlineData("agent.ChooseYesNoAsync(question, intent, ct)", 1)]
    [InlineData("agent.ChooseYesNoAsync(question: q, intent: BotIntent.Ramp, ct: ct)", 1)]
    [InlineData("agent?.ChooseYesNoAsync(q, may.Intent, ct)", 1)]
    [InlineData("agent.ChooseYesNoAsync(ctx.Game, \"Mill?\", CardName, ctx.Ct)", 0)]
    [InlineData("agent.ChooseOptionalAsync(q, BotIntent.Tutor, CardName, ct)", 0)]
    public void TheScan_FindsTheIntentOnlyOverload(string call, int expected)
    {
        var source = $"class C {{ async void M() {{ await {call}; }} }}";
        Scan(source, "C.cs").Should().HaveCount(expected);
    }
}
