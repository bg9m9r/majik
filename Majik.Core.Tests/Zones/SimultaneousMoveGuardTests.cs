using Majik.TestSupport;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #5293 — cards the rules move at the same time ("destroy all", "exile all",
/// "each player sacrifices", "return all", a state-based action check, CR
/// 704.3, 603.10a) move through one simultaneous move
/// (<see cref="Majik.Core.Services.ZoneService.Simultaneously"/> or
/// <see cref="Majik.Core.Services.ZoneService.MoveCardsTo"/>), not one at a
/// time: one at a time, a creature dying first stops seeing the others die and
/// an effect that ends with it ("for as long as") ends before they are looked
/// at.
/// <para>This guard counts, per file of <c>Majik.Core</c>, the loops whose
/// body moves a card (<c>MoveCard</c>, <c>MoveCardTo</c>, <c>MoveToGraveyard</c>,
/// <c>MoveToExile</c>, <c>BounceToHand</c>, <c>Sacrifice</c>, …) with no
/// simultaneous move opened in the lines before the loop, against the
/// shrink-only list <c>Zones/one-by-one-move-sites.tsv</c>. A new loop fails:
/// open <c>ZoneService.SimultaneouslyIn(...)</c> around it, or move the cards
/// with <c>MoveCardsTo</c>. A loop whose moves really are separate events (a
/// "reveal until" that stops on a card, one card per resolution) is listed
/// with the rest until reviewed; a listed file whose count drops must lower its
/// entry. Regenerate with <c>MAJIK_UPDATE_ONE_BY_ONE_MOVE_SITES=1</c>.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class SimultaneousMoveGuardTests
{
    // Not a loop over the printed lines of a text: each builds an ability of its own.
    private static readonly Regex LoopHeader = new(@"^\s*(?:await\s+)?(?:foreach\s*\((?!Match\s)|(?:for|while)\s*\()");

    private static readonly Regex Move = new(
        @"\b(?:MoveCard|MoveCardTo|MoveToGraveyard|MoveToExile|MoveToLibrary|BounceToHand|ReturnToOwnersHand|ExileFaceDown"
        + @"|Sacrifice|SacrificeIfYouControl|PutOntoBattlefieldTapped|PutOntoBattlefield)(?:Async)?\s*\(");

    private static readonly Regex Together = new(@"\b(?:Simultaneously(?:In)?|MoveCardsTo(?:Async)?)\s*\(");

    /// <summary>The mechanism itself.</summary>
    private static readonly HashSet<string> Mechanism = new(StringComparer.Ordinal)
    {
        "Services/ZoneService.cs", "Services/ZoneService.Simultaneous.cs",
    };

    /// <summary>How far before a loop a simultaneous move may be opened.</summary>
    private const int LinesBefore = 12;

    [Fact]
    public void NoNewLoopMovesCardsOneByOne()
    {
        var found = Scan(CoreRoot());
        var listPath = Path.Combine(TestsRoot(), "Zones", "one-by-one-move-sites.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_ONE_BY_ONE_MOVE_SITES") == "1")
        {
            File.WriteAllLines(listPath, new[] { "# kind\tfile\tcount (#5293; shrink-only; MAJIK_UPDATE_ONE_BY_ONE_MOVE_SITES=1)" }
                .Concat(found.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => $"loop\t{kv.Key}\t{kv.Value}")));
        }

        var listed = File.ReadAllLines(listPath)
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'))
            .ToDictionary(f => f[1], f => int.Parse(f[2]));

        var unlisted = found.Where(kv => kv.Value > listed.GetValueOrDefault(kv.Key))
            .Select(kv => $"{kv.Key} ({kv.Value})").ToList();
        unlisted.Should().BeEmpty(
            "cards the rules move at the same time move through one simultaneous move: open "
            + "ZoneService.SimultaneouslyIn(...) around the loop or use ZoneService.MoveCardsTo (#5293, CR 704.3, 603.10a)");
        var stale = listed.Where(kv => found.GetValueOrDefault(kv.Key) < kv.Value)
            .Select(kv => $"{kv.Key} ({found.GetValueOrDefault(kv.Key)} of {kv.Value})").ToList();
        stale.Should().BeEmpty($"a listed site is gone: lower or remove its entry; {GeneratedTables.HowToRegenerate("onebyone")}");
    }

    /// <summary>The scan finds a loop that moves cards one by one and not one
    /// inside a simultaneous move.</summary>
    [Fact]
    public void TheScan_TellsALoopInsideASimultaneousMoveFromOneOutside()
    {
        string[] outside =
        [
            "void A() {",
            "    foreach (var c in cards)",
            "    {",
            "        OracleSpellBinder.MoveToGraveyard(c, reason);",
            "    }",
            "}",
        ];
        string[] inside =
        [
            "void A() {",
            "    using var together = ZoneService.SimultaneouslyIn(caster);",
            "    foreach (var c in cards) Fx.Sacrifice(c);",
            "}",
        ];

        CountIn(outside).Should().Be(1);
        CountIn([.. outside.Select(line => line.Replace("OracleSpellBinder.MoveToGraveyard(c, reason)", "await Fx.SacrificeAsync(c, rc)"))])
            .Should().Be(1, "the awaited form moves one card too (#5516)");
        CountIn(inside).Should().Be(0);
        string[] direct =
        [
            "foreach (var card in cards) {",
            "    player.Zones.Graveyard.RemoveCard(card);",
            "    player.Zones.Exile.AddCard(card);",
            "}",
        ];
        CountIn(direct).Should().Be(1);
        CountIn(["if (ok) foreach (var c in selected) { GetZone(ZoneType.Graveyard)", "    .RemoveCard(c);",
            "    GetZone(ZoneType.Exile).AddCard(c); }"]).Should().Be(1);
        CountIn(["zones.MoveCardsTo(otherCards);", .. direct]).Should().Be(1,
            "a different instruction cannot group the direct writes");
        CountIn([.. direct.Select(line => line.Replace("Exile", "Graveyard"))]).Should().Be(0);
        CountIn(["for (int i = 0; i < n; i++) { source.RemoveCard(cards[i]); target.InsertCardAt(0, cards[i]); }"])
            .Should().Be(1);

    }

    private static Dictionary<string, int> Scan(string root)
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rel in SourceFiles(root))
        {
            if (Mechanism.Contains(rel)) continue;
            var count = CountIn(File.ReadAllLines(Path.Combine(root, rel)));
            if (count > 0) found[rel] = count;
        }
        return found;
    }

    /// <summary>Loops (outermost only) whose body moves a card, with no
    /// simultaneous move opened up to <see cref="LinesBefore"/> lines before.</summary>
    private static int CountIn(string[] lines)
    {
        var direct = DirectTransfers(lines);
        var count = direct.Count;
        for (var i = 0; i < lines.Length; i++)
        {
            if (IsComment(lines[i]) || !LoopHeader.IsMatch(lines[i])) continue;
            var end = BodyEnd(lines, i);
            var moves = false;
            for (var j = i; j <= end && !moves; j++) moves = !IsComment(lines[j]) && Move.IsMatch(lines[j]);
            if (moves && !direct.Any(line => line >= i && line <= end))
            {
                var together = false;
                for (var j = Math.Max(0, i - LinesBefore); j < i && !together; j++)
                    together = !IsComment(lines[j]) && Together.IsMatch(lines[j]);
                if (!together) count++;
            }
            // An inner loop of a counted or exempt loop is the same site.
            i = Math.Max(i, end);
        }
        return count;
    }

    // Inspect the actual receiver, including aliased zones, GetZone(...) and multiline calls.
    // A transfer belongs to its own loop. A callback built inside a loop runs later.
    private static HashSet<int> DirectTransfers(string[] lines)
    {
        if (!lines.Any(line => line.Contains("RemoveCard", StringComparison.Ordinal))
            || !lines.Any(line => line.Contains("AddCard", StringComparison.Ordinal) || line.Contains("InsertCardAt", StringComparison.Ordinal)))
            return [];
        var tree = CSharpSyntaxTree.ParseText(string.Join("\n", lines));
        var receivers = new Dictionary<StatementSyntax, (List<ExpressionSyntax> From, List<ExpressionSyntax> To)>();
        foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax member) continue;
            var method = member.Name.Identifier.ValueText;
            if (method is not ("RemoveCard" or "AddCard" or "InsertCardAt")) continue;
            var loop = call.Ancestors().FirstOrDefault(node => node is CommonForEachStatementSyntax or ForStatementSyntax
                or WhileStatementSyntax or DoStatementSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
            if (loop is not StatementSyntax statement || statement is LocalFunctionStatementSyntax) continue;
            if (!receivers.TryGetValue(statement, out var pair)) receivers.Add(statement, pair = ([], []));
            (method == "RemoveCard" ? pair.From : pair.To).Add(member.Expression);
        }
        return receivers.Where(entry => entry.Value.From.Any(source =>
                entry.Value.To.Any(destination => !source.IsEquivalentTo(destination))))
            .Select(entry => tree.GetLineSpan(entry.Key.Span).StartLinePosition.Line).ToHashSet();
    }

    private static bool IsComment(string line)
    {
        var code = line.TrimStart();
        return code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith('*');
    }

    /// <summary>The last line of the loop starting at <paramref name="header"/>:
    /// its braces matched, or its one statement (to the first ';' at depth 0).</summary>
    private static int BodyEnd(string[] lines, int header)
    {
        var depth = 0;
        var parens = 0;
        var openedBrace = false;
        var headerDone = false;
        for (var i = header; i < lines.Length; i++)
        {
            var line = lines[i];
            var comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) line = line[..comment];
            foreach (var ch in line)
            {
                if (!headerDone)
                {
                    if (ch == '(') parens++;
                    else if (ch == ')' && --parens == 0) headerDone = true;
                    continue;
                }
                if (ch == '{') { depth++; openedBrace = true; }
                else if (ch == '}' && --depth == 0 && openedBrace) return i;
                else if (ch == ';' && !openedBrace && depth == 0) return i;
            }
        }
        return lines.Length - 1;
    }

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith("bin/", StringComparison.Ordinal) && !rel.StartsWith("obj/", StringComparison.Ordinal))
            .OrderBy(rel => rel, StringComparer.Ordinal);

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests project root.");
    }

    private static string CoreRoot() => Path.Combine(Directory.GetParent(TestsRoot())!.FullName, "Majik.Core");
}
