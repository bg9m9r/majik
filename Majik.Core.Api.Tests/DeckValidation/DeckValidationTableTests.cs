using Majik.TestSupport;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// Guard for the deck validation tables (#3825, #3827, #4334). Each validated
/// deck has a checked-in table, <c>&lt;deck&gt;-validation.tsv</c>, one row per
/// printed line naming the tests that prove it (rows sorted, no totals).
/// The test fails when the table no longer matches the deck list, the card data
/// or the tests (regenerate with <c>MAJIK_UPDATE_DECK_VALIDATION=1</c> and
/// review the diff), when a <see cref="ValidatesAttribute"/> names a card or
/// line that no validated deck has, or when the unproved lines differ from
/// <see cref="UnprovedLines"/>: every unproved line must be listed with its
/// issue, and a listed line that is now proved must be removed.
/// </summary>
[Trait("Category", "Guard")]
public class DeckValidationTableTests(ITestOutputHelper output)
{
    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    public void EveryValidatesAttribute_NamesAPrintedLineOfACard()
    {
        // #4886: a card outside the validated decks is proved the same way,
        // for its done record, with a definition or without one (#4937).
        // A deck's list may name a card by a reprint's name (Assaultron Invader).
        var inADeck = DeckValidation.Decks.SelectMany(DeckValidation.Rows).Select(r => (r.Card, r.Line)).ToHashSet();
        var repo = new Majik.Core.CardData.EmbeddedCardRepository();
        DeckValidation.Proofs().Select(g => g.Key)
            .Where(k => !inADeck.Contains(k)
                && (repo.GetByName(k.Card) is not { } row || row.Name != k.Card || DeckValidation.Lines(row).All(l => l.Line != k.Line)))
            .Select(k => $"{k.Card} line {k.Line}")
            .Should().BeEmpty("a [Validates] must name a printed line of a card, by the card's name in the card data");
    }

    [Theory]
    [InlineData("Burn")]
    [InlineData("Yawg")]
    [InlineData("EldraziTron")]
    [InlineData("AureliaAggro")]
    [InlineData("TasigurValue")]
    public void TheDecksValidationTable_IsCurrent_AndItsUnprovedLinesAreEachListedWithAnIssue(string deck)
    {
        var rows = DeckValidation.Rows(deck);
        var unproved = rows.Where(r => r.Tests.Count == 0).Select(r => Key(r)).ToList();
        output.WriteLine($"DECK VALIDATION {deck}: {DeckValidation.Cards(deck).Count} cards, {rows.Count} lines, {rows.Count - unproved.Count} proved, {unproved.Count} unproved");

        var text = DeckValidation.Table(deck);
        var path = Path.Combine(Here(), $"{deck.ToLowerInvariant()}-validation.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_DECK_VALIDATION") == "1")
        {
            File.WriteAllText(path, text);
            RemoveProvedLines(deck, unproved);
            return;
        }
        var expected = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
        var gone = expected.Split('\n').Except(text.Split('\n')).ToList();
        var added = text.Split('\n').Except(expected.Split('\n')).ToList();
        foreach (var l in gone.Take(40)) output.WriteLine($"expected: {l}");
        foreach (var l in added.Take(40)) output.WriteLine($"actual:   {l}");
        (gone.Count + added.Count).Should().Be(0,
            $"{Path.GetFileName(path)} must match the deck list, the card data and the [Validates] tests; {GeneratedTables.HowToRegenerate("validation")}");

        var listed = UnprovedLines.Entries.Keys.Where(k => k.StartsWith(deck + "|", StringComparison.Ordinal)).ToList();
        unproved.Except(listed).Should().BeEmpty(
            "an unproved line must be listed in UnprovedLines with the open issue that will prove it (Deck|Card|Line)");
        listed.Except(unproved).Should().BeEmpty(
            $"these lines are proved (or do not exist) now: remove them from UnprovedLines, it only shrinks; {GeneratedTables.HowToRegenerate("validation")}");
    }

    /// <summary>The regeneration takes out of <see cref="UnprovedLines"/> the
    /// deck's lines that are proved or gone (#5085); none is added.</summary>
    private static void RemoveProvedLines(string deck, IReadOnlyCollection<string> unproved)
    {
        var path = Path.Combine(Here(), "UnprovedLines.cs");
        var source = File.ReadAllText(path);
        var left = GeneratedTables.WithoutEntries(source, nameof(UnprovedLines.Entries), UnprovedLines.Entries.Keys
            .Where(k => k.StartsWith(deck + "|", StringComparison.Ordinal) && !unproved.Contains(k)).ToList());
        if (left != source) File.WriteAllText(path, left);
    }

    [Fact]
    public void TheUnprovedLineList_IsSorted_WellFormed_AndEachEntryNamesAnIssue()
    {
        var keys = UnprovedLines.Entries.Keys.ToList();
        keys.Should().Equal(keys.OrderBy(k => k, StringComparer.Ordinal), "one entry per line, sorted, so parallel edits merge");
        foreach (var k in keys)
        {
            var parts = k.Split('|');
            (parts.Length == 3 && int.TryParse(parts[2], out _)).Should().BeTrue($"'{k}' must be Deck|Card|Line");
        }
        UnprovedLines.Entries.Where(e => e.Value <= 0).Select(e => e.Key).Should().BeEmpty("every unproved line names its issue");
    }

    [Fact]
    public void EveryIssueNamedByAnExceptionList_IsStillOpen_OnlineOptIn()
    {
        if (Environment.GetEnvironmentVariable("MAJIK_CHECK_DECK_VALIDATION_ISSUES") != "1") return;
        var issues = UnprovedLines.Entries.Values
            .Concat(CharacteristicsInAGameTests.NotYet.Values.Select(IssueOf))
            .Distinct().OrderBy(i => i);
        var closed = new List<int>();
        foreach (var n in issues)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("gh", $"issue view {n} -R Majik-Gaming-LLC/majik --json state --jq .state")
            { RedirectStandardOutput = true, UseShellExecute = false };
            using var p = System.Diagnostics.Process.Start(psi)!;
            var state = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            if (state != "OPEN") closed.Add(n);
        }
        closed.Should().BeEmpty("an unproved line must name an open issue");
    }

    private static int IssueOf(string reason) =>
        System.Text.RegularExpressions.Regex.Match(reason, @"#(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;

    private static string Key(DeckValidation.Row r) => $"{r.Deck}|{r.Card}|{r.Line}";
}
