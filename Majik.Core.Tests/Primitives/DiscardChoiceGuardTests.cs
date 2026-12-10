using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// #4970 — CR 701.9a: a player who discards a card chooses it, unless the effect
/// says otherwise (at random, CR 701.9b). The engine once had a
/// <c>Fx.Discard(player, n)</c> that took the first cards of the hand and asked
/// nobody, at twenty-one call sites. This guard keeps that out:
/// <list type="number">
/// <item><c>Fx</c> has no member that discards cards it picks itself;</item>
/// <item>every call of <c>Fx.DiscardCard</c> (the move of one discard, which
/// takes the card it is given) is given a card that was asked for: the card is a
/// parameter of the method (its caller chose it), or the method asks a seat
/// (<c>IDecisions.Ask</c>, <c>DiscardChoice</c>, <c>EachPlayer</c>, an agent's
/// choice), or it is in <see cref="Known"/> with the rule that makes it right.</item>
/// </list>
/// </summary>
[Trait("Category", "Guard")]
public sealed class DiscardChoiceGuardTests(ITestOutputHelper output)
{
    /// <summary>Where a method gets its card from a seat.</summary>
    private static readonly Regex Asks = new(
        @"\bAsk\w*\(|\bChoose\w*\(|DiscardChoice\.|EachPlayer\.|\bDecision\b|ChooseOne<|ChooseSome<|\bFromHandAsync\(|PlayerDecisions\.",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Calls that give a card they did not ask for, per file: how many, and the
    /// rule. Shrink-only.
    /// </summary>
    private static readonly Dictionary<string, (int Sites, string Reason)> Known = new()
    {
        ["DiscardChoice.cs"] = (1, "carries out what the players chose, or what the random numbers picked (CR 701.9a, 701.9b)"),
        ["EachPlayer.cs"] = (1, "carries out what each player chose through DiscardDecision (CR 101.4, 701.9a)"),
        ["DiscardACardCost.cs"] = (1, "the card is the player's choice at the cost prompt (CR 601.2b, 601.2h, ChosenDiscard.Resolve)"),
        ["DiscardACreatureCardCost.cs"] = (1, "the card is the player's choice at the cost prompt (CR 601.2b, 601.2h)"),
        ["DiscardALandCardCost.cs"] = (1, "the card is the player's choice at the cost prompt (CR 601.2b, 601.2h)"),
        ["DiscardCardsAdditionalCost.cs"] = (1, "the cards are the player's choice at the cost prompt (CR 601.2b, 601.2h, ChosenCards.Resolve)"),
        ["DiscardCardsCost.cs"] = (1, "the cards are the player's choice at the cost prompt (CR 601.2b, 601.2h, ChosenCards.Resolve)"),
        ["DiscardSelfCost.cs"] = (1, "\"discard this card\": the card is named by the cost itself (CR 702.29a, 601.2h)"),
        ["DiscardXCardsAdditionalCost.cs"] = (1, "the cards are the player's choice at the cost prompt (CR 601.2b, 601.2h)"),
        ["IChooseCardToDiscardCost.cs"] = (1, "the card is the player's choice at the cost prompt (CR 601.2b, 601.2h)"),
        ["PitchAndDiscardAlternativeCost.cs"] = (1, "the cards are the player's choice when the alternative cost is announced (CR 118.9, 601.2b, 601.2h)"),
        ["PrintedAlternativeCost.cs"] = (1, "the cards are the player's choice when the alternative cost is announced (CR 118.9, 601.2b, 601.2h)"),
    };

    internal sealed record Site(string File, int Line, string Text)
    {
        public override string ToString() => $"{File}:{Line}: {Text}";
    }

    /// <summary>The calls of <c>DiscardCard</c> in <paramref name="source"/> that are given a card nobody was asked for.</summary>
    internal static IEnumerable<Site> Scan(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = call.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.Text,
                IdentifierNameSyntax i => i.Identifier.Text,
                _ => null,
            };
            if (name != "DiscardCard" || call.ArgumentList.Arguments.Count < 2) continue;

            var card = call.ArgumentList.Arguments[1].Expression;
            var member = call.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault(static m => m is not TypeDeclarationSyntax);
            if (member is null) continue;
            var text = member.ToString();
            var parameters = call.Ancestors()
                .SelectMany(static a => a switch
                {
                    BaseMethodDeclarationSyntax method => method.ParameterList.Parameters.Select(static p => p.Identifier.Text),
                    LocalFunctionStatementSyntax local => local.ParameterList.Parameters.Select(static p => p.Identifier.Text),
                    ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters.Select(static p => p.Identifier.Text),
                    SimpleLambdaExpressionSyntax lambda => [lambda.Parameter.Identifier.Text],
                    _ => Enumerable.Empty<string>(),
                })
                .ToHashSet();

            var givenByTheCaller = card is IdentifierNameSyntax id && parameters.Contains(id.Identifier.Text);
            if (givenByTheCaller || Asks.IsMatch(text)) continue;
            yield return new Site(file, call.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                Regex.Replace(call.ToString(), @"\s+", " "));
        }
    }

    [Fact]
    public void Fx_HasNoDiscardThatPicksTheCardsItself()
    {
        var picking = typeof(Fx)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(static m => m.Name.StartsWith("Discard", StringComparison.Ordinal) && m.Name != nameof(Fx.DiscardCard))
            .Select(static m => m.ToString())
            .ToList();

        picking.Should().BeEmpty(
            "a discard asks the discarding player which card (CR 701.9a): use DiscardChoice, "
            + "which asks a seat of the game (or picks at random, CR 701.9b, when the card says so)");
    }

    [Fact]
    public void EveryCallOfDiscardCard_IsGivenACardThatWasAskedFor()
    {
        var found = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" }
            .Select(project => Path.Combine(Majik.Core.Tests.Services.ApnapOrderGuardTests.RepoRoot(), project))
            .Where(Directory.Exists)
            .SelectMany(static project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Scan(File.ReadAllText(f), Path.GetFileName(f)))
            .GroupBy(static s => s.File)
            .ToDictionary(static g => g.Key, static g => g.ToList());
        output.WriteLine($"{found.Sum(static f => f.Value.Count)} unasked calls in {found.Count} files; {Known.Count} known");

        var problems = new List<string>();
        foreach (var (file, sites) in found)
        {
            var allowed = Known.TryGetValue(file, out var known) ? known.Sites : 0;
            if (sites.Count > allowed) problems.Add($"{file}: {sites.Count} (known: {allowed})\n  " + string.Join("\n  ", sites));
        }
        foreach (var (file, known) in Known)
        {
            var now = found.TryGetValue(file, out var sites) ? sites.Count : 0;
            if (now < known.Sites) problems.Add($"{file}: fell from {known.Sites} to {now}: lower or remove its Known entry (shrink-only)");
        }
        foreach (var problem in problems) output.WriteLine(problem);

        problems.Should().BeEmpty(
            "the player who discards chooses the card (CR 701.9a): ask them with DiscardChoice (a random discard says so: CR 701.9b)");
    }

    [Fact]
    public void EveryKnownCall_SaysWhichRuleMakesItRight()
    {
        Known.Where(static k => !k.Value.Reason.Contains("CR ", StringComparison.Ordinal)).Select(static k => k.Key)
            .Should().BeEmpty("a card the player did not choose is right only by a rule: cite it");
    }

    // ── The scan sees what it must ──────────────────────────────────────

    private static string InAMethod(string body) =>
        "class C { void M(Player me, ICard given) {\n" + body + "\n} }";

    [Theory]
    [InlineData("var pick = me.Zones.Hand.GetCards().First(); Fx.DiscardCard(me, pick, wasCost: false);")]
    [InlineData("foreach (var c in me.Zones.Hand.GetCards().Take(2).ToList()) Fx.DiscardCard(me, c, wasCost: false);")]
    [InlineData("Fx.DiscardCard(me, me.Zones.Hand.GetCards().Last(), false);")]
    public void TheScan_FlagsADiscardOfACardNobodyWasAskedFor(string body) =>
        Scan(InAMethod(body), "Sample.cs").Should().ContainSingle();

    [Theory]
    [InlineData("Fx.DiscardCard(me, given, wasCost: false);")]
    [InlineData("var pick = await decisions.Ask(new ChooseOne<ICard>(me, ctx, hand)); Fx.DiscardCard(me, pick!, false);")]
    [InlineData("var pick = await DiscardChoice.DiscardAsync(rc, me, 1); Fx.DiscardCard(me, pick[0], false);")]
    public void TheScan_PassesADiscardOfAskedOrGivenCard(string body) =>
        Scan(InAMethod(body), "Sample.cs").Should().BeEmpty();
}
