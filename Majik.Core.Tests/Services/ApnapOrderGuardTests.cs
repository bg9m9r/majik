using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Services;

/// <summary>
/// #4780 — CR 101.4, 603.3b: no engine code orders players, or what belongs
/// to them, except through <c>ApnapOrdering</c>, and none asks several players
/// one after another except in an order that came from it (<c>EachPlayer</c>,
/// <c>ApnapDecisions.AskInApnapOrder</c>, <c>ContextOpponents.Of</c>). A
/// two-player table hides every such shortcut: "the active player, then
/// everyone else" and "in seat order" are both right there, and both wrong at
/// three seats or when the active player is not the first seat.
///
/// <para>The scan reads the source of <c>Majik.Core</c> and
/// <c>Majik.Core.Api</c> for four shapes:</para>
/// <list type="number">
/// <item>a loop over players whose body waits for something (a question to a
/// player, or a move that may ask one) and whose sequence did not come from
/// the helper;</item>
/// <item>a loop over players that changes the game as it goes (damage, a
/// move, a draw: each may offer its player a replacement effect, CR 616.1,
/// and several players draw in APNAP order, CR 121.2c), or gathers what a
/// later loop changes, and whose sequence did not come from the helper;</item>
/// <item>a seat found by arithmetic on the number of players (<c>(i + 1) %
/// players.Count</c>);</item>
/// <item>a sort or grouping by the active player, or of triggered abilities
/// by their controller.</item>
/// </list>
/// What is left is listed in <see cref="Known"/> with the rule that makes it
/// right: the turn passing to the next player and priority passing to the
/// next player are the turn order itself, not an order of choices.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ApnapOrderGuardTests(ITestOutputHelper output)
{
    /// <summary>One shape the scan found.</summary>
    internal sealed record Site(string File, int Line, string Shape, string Text)
    {
        public override string ToString() => $"{File}:{Line}: {Shape}: {Text}";
    }

    internal const string LoopThatWaits = "loop over players that waits";
    internal const string LoopThatActs = "loop over players that changes the game";
    internal const string SeatArithmetic = "seat arithmetic";
    internal const string OrderedByHand = "ordered by hand";

    /// <summary>
    /// The sites that are right as they stand, per file and shape: how many,
    /// and the rule. Shrink-only: a new site goes through the helper.
    /// </summary>
    private static readonly Dictionary<(string File, string Shape), (int Sites, string Reason)> Known = new()
    {
        [("GameDriver.cs", LoopThatActs)] =
            (1, "each player shuffles before the game (CR 103.3): nobody chooses, and a replay draws its random numbers seat by seat"),
        [("GameStateCloner.cs", LoopThatActs)] =
            (1, "a copy of the game gets each zone as it is, seat by seat: nothing happens to a player (CR 101.4 orders choices and actions)"),
        [("TokensCeaseToExistCheck.cs", LoopThatActs)] =
            (1, "a token ceasing to exist is no zone change anything replaces or a player chooses about (CR 704.5d)"),
        [("GameDriver.cs", SeatArithmetic)] =
            (2, "the turn passes to the next player in turn order (CR 500.1, 103.8); not an order of choices"),
        [("PriorityManager.cs", SeatArithmetic)] =
            (2, "priority passes to the next player in turn order (CR 117.3d); not an order of choices"),
        [("Game.Leaving.cs", SeatArithmetic)] =
            (1, "the next player in turn order still in the game receives priority or makes a rule's choice for one who left (CR 800.4a, 800.4h, 800.4j); not an order of choices"),
        [("TurnManager.cs", SeatArithmetic)] =
            (2, "the turn passes to the next player in turn order (CR 500.1); not an order of choices"),
    };

    /// <summary>Where a sequence of players may come from to be asked in order.</summary>
    private static readonly Regex FromTheHelper = new(
        @"^(?:Majik\.Core\.(?:Services|Primitives|CardData)\.)?(?:Services\.)?"
        + @"(?:ApnapOrdering\.\w+|EachPlayer\.\w+(?:<.*>)?|ContextOpponents\.Of|EveryBattlefield\.Players"
        // GameContext.Opponents is ApnapOrdering.Opponents.
        + @"|(?:\w+\.)*Game\.Opponents)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex NamesPlayers = new(
        @"AllPlayers|Opponents\b|[Pp]layers\b|opponents\b|[Ss]eats\b", RegexOptions.CultureInvariant);

    private static readonly Regex CountsPlayers = new(
        @"(?:[Pp]layers|[Oo]pponents|[Ss]eats)\w*\s*\.\s*Count\b", RegexOptions.CultureInvariant);

    private static readonly Regex NamesTheActivePlayer = new(
        @"\b_?[Aa]ctivePlayer\b|IsActivePlayer|ActiveAmong", RegexOptions.CultureInvariant);

    private static readonly Regex ByController = new(@"=>\s*\w+\s*\.\s*Controller\b", RegexOptions.CultureInvariant);
    private static readonly Regex NamesTriggers = new(@"[Tt]rigger|_pending\b", RegexOptions.CultureInvariant);

    private static readonly string[] Sorts =
        ["OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "GroupBy", "ToLookup", "Sort"];

    private static readonly string[] PerItem = ["Select", "SelectMany", "ForEach", "Aggregate"];

    /// <summary>Calls that change the game, by name; every <c>Fx</c> call but
    /// <c>Fx.Inline</c> is one too.</summary>
    private static readonly Regex Changes = new(
        @"^(?:Move(?:To\w+|Card)?(?:Async)?|AddCard|RemoveCard|(?:Sacrifice|Destroy|Discard|Draw|Mill|DealDamage|CreateToken|Shuffle|ReturnTo|PutOnto)\w*|BounceToHand|CompleteDraw|LoseLife|GainLife)$",
        RegexOptions.CultureInvariant);

    // ── The scan ────────────────────────────────────────────────────────

    internal static IEnumerable<Site> Scan(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        Site At(SyntaxNode node, string shape, string text) =>
            new(file, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, shape, Regex.Replace(text, @"\s+", " ").Trim());

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                // 1. foreach (var player in <players>) { … await … }
                // 2. foreach (var player in <players>) { … Fx.DealDamage … }
                case CommonForEachStatementSyntax loop when OverPlayersOutOfOrder(loop):
                {
                    var text = $"foreach (… in {loop.Expression})";
                    if (Waits(loop.Statement)) yield return At(loop, LoopThatWaits, text);
                    else if (ChangesTheGame(loop.Statement) || GathersWhatIsChanged(loop)) yield return At(loop, LoopThatActs, text);
                    break;
                }

                // 1. for (i = 0; i < players.Count; i++) { … await … }
                case ForStatementSyntax loop when loop.Condition is { } condition
                    && CountsPlayers.IsMatch(condition.ToString()) && Waits(loop.Statement):
                    yield return At(loop, LoopThatWaits, $"for (…; {condition}; …)");
                    break;

                // 1. players.Select(async player => …)
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax call } invocation
                    when PerItem.Contains(call.Name.Identifier.Text)
                        && invocation.ArgumentList.Arguments.Any(static a =>
                            a.Expression is AnonymousFunctionExpressionSyntax { AsyncKeyword.RawKind: not 0 }):
                {
                    var head = Head(Origin(call.Expression, invocation));
                    if (NamesPlayers.IsMatch(head) && !FromTheHelper.IsMatch(head))
                        yield return At(invocation, LoopThatWaits, $"{call.Expression}.{call.Name}(async …)");
                    break;
                }

                // 3. (index + 1) % players.Count
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.ModuloExpression } modulo
                    when CountsPlayers.IsMatch(modulo.Right.ToString()):
                    yield return At(modulo, SeatArithmetic, modulo.ToString());
                    break;

                // 4. .OrderBy(x => x == activePlayer ? 0 : 1), triggers.GroupBy(t => t.Controller)
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax sort } invocation
                    when Sorts.Contains(sort.Name.Identifier.Text):
                {
                    var arguments = invocation.ArgumentList.ToString();
                    if (NamesTheActivePlayer.IsMatch(arguments)
                        || (ByController.IsMatch(arguments) && NamesTriggers.IsMatch(Origin(sort.Expression, invocation).ToString())))
                    {
                        yield return At(invocation, OrderedByHand, $"….{sort.Name}{arguments}");
                    }
                    break;
                }
            }
        }
    }

    private static bool OverPlayersOutOfOrder(CommonForEachStatementSyntax loop)
    {
        var head = Head(Origin(loop.Expression, loop));
        return NamesPlayers.IsMatch(head) && !FromTheHelper.IsMatch(head);
    }

    private static bool ChangesTheGame(SyntaxNode body) =>
        body.DescendantNodesAndSelf(static n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<InvocationExpressionSyntax>()
            .Any(static call => call.Expression switch
            {
                MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "Fx" } } m =>
                    m.Name.Identifier.Text != "Inline",
                MemberAccessExpressionSyntax m => Changes.IsMatch(m.Name.Identifier.Text),
                IdentifierNameSyntax name => Changes.IsMatch(name.Identifier.Text),
                _ => false,
            });

    /// <summary>Whether the loop fills a list that a later loop of the same
    /// block changes the game over (a sweep that collects, then destroys):
    /// the later loop runs in the order this one collected.</summary>
    private static bool GathersWhatIsChanged(CommonForEachStatementSyntax loop)
    {
        var filled = loop.Statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .Select(static call => call.Expression is MemberAccessExpressionSyntax
            {
                Expression: IdentifierNameSyntax list,
                Name.Identifier.Text: "Add" or "AddRange",
            } ? list.Identifier.Text : null)
            .Where(static name => name is not null)
            .ToHashSet();
        return filled.Count > 0
            && loop.Parent is BlockSyntax block
            && block.DescendantNodes().OfType<CommonForEachStatementSyntax>()
                .Any(later => later.SpanStart > loop.Span.End
                    && later.Expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                        .Any(name => filled.Contains(name.Identifier.Text))
                    && ChangesTheGame(later.Statement));
    }

    /// <summary>Whether <paramref name="body"/> waits for something of its
    /// own (not inside a lambda or local function it only declares).</summary>
    private static bool Waits(SyntaxNode body) =>
        body.DescendantNodesAndSelf(static n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .Any(static n => n is AwaitExpressionSyntax
                || n is MemberAccessExpressionSyntax { Name.Identifier.Text: "GetAwaiter" or "AgentFor" or "DecisionsOf" }
                || n is MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.Text: "AgentRegistry" },
                    Name.Identifier.Text: "Get",
                });

    /// <summary>What <paramref name="expression"/> was made from: a local
    /// declared in the same member is followed to its initializer, once for
    /// each step (<c>var opponents = ContextOpponents.Of(…); foreach (… in
    /// opponents)</c>).</summary>
    private static ExpressionSyntax Origin(ExpressionSyntax expression, SyntaxNode use)
    {
        for (var depth = 0; depth < 4 && expression is IdentifierNameSyntax name; depth++)
        {
            var member = use.Ancestors().FirstOrDefault(static a => a is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax);
            var declared = member?.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .FirstOrDefault(d => d.Identifier.Text == name.Identifier.Text && d.Initializer is not null);
            if (declared?.Initializer is null) break;
            expression = declared.Initializer.Value;
        }
        return expression;
    }

    /// <summary>The part of <paramref name="expression"/> that says where the
    /// sequence comes from: what is called, without its arguments, and without
    /// the filters and conversions hung on it (<c>ContextOpponents.Of(ctx,
    /// me).Where(…).ToList()</c> is <c>ContextOpponents.Of</c>).</summary>
    private static string Head(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax p: expression = p.Expression; continue;
                case AwaitExpressionSyntax a: expression = a.Expression; continue;
                case PostfixUnaryExpressionSyntax u: expression = u.Operand; continue;
                case CastExpressionSyntax c: expression = c.Expression; continue;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b: expression = b.Left; continue;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax m }
                    when m.Name.Identifier.Text is "Where" or "ToList" or "ToArray" or "Take" or "Skip" or "Distinct"
                        or "SelectMany" or "ConfigureAwait" or "AsEnumerable" or "OfType" or "Cast" or "Except" or "Append" or "Prepend" or "Concat":
                    expression = m.Expression; continue;
                case InvocationExpressionSyntax i: return i.Expression.ToString();
                default: return expression.ToString();
            }
        }
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    internal static List<Site> ScanEngine() =>
        new[] { "Majik.Core", "Majik.Core.Api" }
            .Select(project => Path.Combine(RepoRoot(), project))
            .SelectMany(static project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(static f => Scan(File.ReadAllText(f), Path.GetFileName(f)))
            .ToList();

    // ── The guard ───────────────────────────────────────────────────────

    [Fact]
    public void NoEngineCode_OrdersPlayersOrAsksThemInTurn_ExceptThroughTheHelper()
    {
        var found = ScanEngine().GroupBy(static s => (s.File, s.Shape)).ToDictionary(static g => g.Key, static g => g.ToList());
        output.WriteLine($"{found.Sum(static f => f.Value.Count)} sites in {found.Count} files/shapes; {Known.Count} known");

        var problems = new List<string>();
        foreach (var (key, sites) in found.OrderBy(static f => f.Key.File, StringComparer.Ordinal))
        {
            var allowed = Known.TryGetValue(key, out var known) ? known.Sites : 0;
            if (sites.Count > allowed)
                problems.Add($"{key.File}: {sites.Count} × {key.Shape} (known: {allowed})\n  " + string.Join("\n  ", sites));
        }
        foreach (var (key, known) in Known)
        {
            var now = found.TryGetValue(key, out var sites) ? sites.Count : 0;
            if (now < known.Sites)
                problems.Add($"{key.File}: {key.Shape} fell from {known.Sites} to {now}: lower or remove its Known entry (shrink-only)");
        }

        // Every site, since the assertion below shows only the first.
        foreach (var problem in problems) output.WriteLine(problem);

        problems.Should().BeEmpty(
            "players choose and act in APNAP order (CR 101.4), and triggers go on the stack in it (CR 603.3b): "
            + "take the players from ApnapOrdering / EachPlayer / ContextOpponents.Of, ask them with "
            + "EachPlayer.ChooseAsync or IDecisions.AskInApnapOrder, and order triggers with ApnapOrdering.Triggers");
    }

    [Fact]
    public void EveryKnownSite_SaysWhichRuleMakesItRight()
    {
        Known.Where(static k => !k.Value.Reason.Contains("CR ", StringComparison.Ordinal)).Select(static k => k.Key)
            .Should().BeEmpty("an order that is not APNAP order is right only by a rule: cite it");
    }

    // ── The scan sees what it must ──────────────────────────────────────

    private static string InAMethod(string body) =>
        "class C { async System.Threading.Tasks.Task M(Ctx ctx, Player me, Player activePlayer) {\n" + body + "\n} }";

    [Theory]
    // The loops #4780 replaced: every player in seat order, asked one by one.
    [InlineData("foreach (var pl in ctx.Game.AllPlayers) { await agent.ChooseFromBattlefieldAsync(pl, eligible); }", LoopThatWaits)]
    [InlineData("foreach (var opp in opponents) { var a = AgentRegistry.Get(opp); }", LoopThatWaits)]
    [InlineData("foreach (var opp in ctx.Opponents.Where(o => !o.HasLost).ToList()) await Ask(opp);", LoopThatWaits)]
    [InlineData("var all = players.ToList(); foreach (var p in all) { await Ask(p); }", LoopThatWaits)]
    [InlineData("foreach (var p in players) { Choose(p).GetAwaiter().GetResult(); }", LoopThatWaits)]
    [InlineData("for (var i = 0; i < players.Count; i++) { await Ask(players[i]); }", LoopThatWaits)]
    [InlineData("await Task.WhenAll(ctx.Game.AllPlayers.Select(async p => await Ask(p)));", LoopThatWaits)]
    // A sweep in seat order: each owner is offered their replacements in it.
    [InlineData("foreach (var p in allPlayers) { Fx.DealDamage(p, 2); }", LoopThatActs)]
    [InlineData("foreach (var p in ctx.Game.AllPlayers) { p.LoseLife(1); }", LoopThatActs)]
    [InlineData("var doomed = players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList(); foreach (var c in doomed) MoveToGraveyard(c);", LoopThatActs)]
    [InlineData("{ var all = new List<Card>(); foreach (var p in allPlayers) all.AddRange(p.Cards); foreach (var c in all) Fx.Sacrifice(c); }", LoopThatActs)]
    // The mulligan loop's own rotation.
    [InlineData("var next = players[(start + i) % players.Count];", SeatArithmetic)]
    [InlineData("var next = (index + 1) % _seats.Count;", SeatArithmetic)]
    // The two trigger orders before #4780: "the active player, then everyone else".
    [InlineData("var groups = _pending.GroupBy(t => t.Controller).OrderBy(g => g.Key == activePlayer ? 0 : 1);", OrderedByHand)]
    [InlineData("var ordered = triggers.OrderBy(t => ReferenceEquals(t.Controller, activePlayer) ? 0 : 1).ThenBy(t => t.Timestamp);", OrderedByHand)]
    [InlineData("var byPlayer = pendingTriggers.ToLookup(t => t.Controller);", OrderedByHand)]
    [InlineData("found.Sort((a, b) => IsActivePlayer(a.Owner).CompareTo(IsActivePlayer(b.Owner)));", OrderedByHand)]
    public void TheScan_FindsAnOrderMadeByHand(string body, string shape)
    {
        Scan(InAMethod(body), "Sample.cs").Select(static s => s.Shape).Should().Contain(shape);
    }

    [Theory]
    // An order that came from the helper.
    [InlineData("foreach (var p in ApnapOrdering.Players(ctx.Game)) { await Ask(p); }")]
    [InlineData("foreach (var p in EachPlayer.Of(ctx)) { await Ask(p); }")]
    [InlineData("foreach (var p in EachPlayer.OpponentsOf(ctx, me).Where(o => o.LifeTotal > 0)) { await Ask(p); }")]
    [InlineData("var opponents = ContextOpponents.Of(ctx, me).ToList(); foreach (var p in opponents) { await Ask(p); }")]
    [InlineData("var chosen = await EachPlayer.ChooseAsync<ICard?>(rc, players, Build).ConfigureAwait(false); foreach (var c in chosen) { Fx.Sacrifice(c); }")]
    [InlineData("foreach (var p in Majik.Core.Services.ApnapOrdering.PlayersThisTurn(players)) { await Ask(p); }")]
    // A loop over players that asks nobody: nothing depends on its order.
    [InlineData("foreach (var p in players) { AgentRegistry.Set(p, agent); }")]
    [InlineData("foreach (var p in ctx.Game.AllPlayers) { total += p.Zones.Hand.Count; }")]
    [InlineData("foreach (var p in ApnapOrdering.PlayersThisTurn(allPlayers)) { Fx.DealDamage(p, 2); }")]
    [InlineData("foreach (var o in rc.Game.Opponents) { Fx.DealDamage(o, 2); }")]
    // Candidates for a target are gathered and changed by nobody.
    [InlineData("{ var pool = new List<object>(); foreach (var p in ctx.AllPlayers) pool.Add(p); return; }")]
    [InlineData("foreach (var p in players) { Func<Task> later = async () => await Ask(p); queue.Add(later); }")]
    // Not a loop over players.
    [InlineData("foreach (var e in BuildEffects(card, me, players)) { await e.ResolveAsync(ctx); }")]
    // A sort that is not by the active player, a grouping that is not of triggers.
    [InlineData("var byController = permanents.GroupBy(p => p.Controller);")]
    [InlineData("var oldest = triggers.OrderBy(t => t.Timestamp);")]
    [InlineData("var half = total % 2;")]
    public void TheScan_LeavesAloneWhatIsInOrderOrHasNone(string body)
    {
        Scan(InAMethod(body), "Sample.cs").Should().BeEmpty();
    }
}
