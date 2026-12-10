using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// Guard for the three-seat table (#4812). It fails when
/// <c>three-seat-proofs.tsv</c> no longer matches the card data, the
/// implemented names and the proofs: a newly implemented card whose text names
/// opponents is a row the file does not have. Regenerate with
/// <c>MAJIK_UPDATE_THREE_SEAT_TABLE=1</c> and review the diff. It also fails
/// when a proof names a line the table does not have, and when the unproved
/// rows of a wording that keeps a list differ from <see cref="UnprovedThreeSeatLines"/>.
/// </summary>
[Trait("Category", "Guard")]
public class ThreeSeatTableTests(ITestOutputHelper output)
{
    [Fact]
    public void AModalWording_RequiresAPlayedClaimForEveryModeThatUsesIt()
    {
        var card = EmbeddedCardRepository.Shared.GetByName("Pick Your Poison")!;
        var line = PrintedLines.Of(card).Single(l => l.IsModal);
        var wording = OpponentWordings.EachOpponent;
        var first = new LineProofClaim("Proof.First", [1]);
        var laterModes = new LineProofClaim("Proof.LaterModes", [2, 3]);

        ThreeSeatTable.Row Row(params LineProofClaim[] claims) =>
            ThreeSeatTable.RowsOf(card.Name, line, claims.ToLookup(_ => (card.Name, line.Number, wording))).Single();

        Action incomplete = () => Row(first);
        incomplete.Should().Throw<InvalidOperationException>()
            .WithMessage("*Pick Your Poison*each opponent*mode 2, mode 3*");

        Row(first, laterModes).Tests.Should().Equal("Proof.First", "Proof.LaterModes");
    }

    [Fact]
    public void AThreeSeatClaim_OnlyNeedsTheModesUsingItsWording()
    {
        var card = EmbeddedCardRepository.Shared.GetByName("Atarka's Command")!;
        var line = PrintedLines.Of(card).Single(l => l.IsModal);
        var wording = OpponentWordings.EachOpponent;

        ThreeSeatTable.Row Row(LineProofClaim proof) => ThreeSeatTable.RowsOf(card.Name, line,
                new[] { proof }.ToLookup(_ => (card.Name, line.Number, wording)))
            .Single(r => r.Wording == wording);

        Row(new LineProofClaim("Proof.Second", [2])).Tests.Should().Equal("Proof.Second");

        Action unrelatedMode = () => Row(new LineProofClaim("Proof.First", [1]));
        unrelatedMode.Should().Throw<InvalidOperationException>()
            .WithMessage("*Atarka's Command*each opponent*Proof.First*mode 1*");
    }

    [Fact]
    public void AThreeSeatWording_InTheHeaderAndModes_RequiresBoth()
    {
        var card = EmbeddedCardRepository.Shared.GetByName("Parapet Thrasher")!;
        var line = PrintedLines.Of(card).Single(l => l.IsModal);
        var wording = OpponentWordings.AnOpponent;
        var modes = new LineProofClaim("Proof.Modes", [1, 2]);
        var header = new LineProofClaim("Proof.Header", []);

        ThreeSeatTable.Row Row(params LineProofClaim[] claims) =>
            ThreeSeatTable.RowsOf(card.Name, line, claims.ToLookup(_ => (card.Name, line.Number, wording))).Single();

        Action missingHeader = () => Row(modes);
        missingHeader.Should().Throw<InvalidOperationException>()
            .WithMessage("*Parapet Thrasher*no game plays the line or header*");

        Row(header, modes).Tests.Should().Equal("Proof.Header", "Proof.Modes");
    }

    [Fact]
    public void AThreeSeatTheoryCase_CannotClaimModesFromOtherCases()
    {
        var card = EmbeddedCardRepository.Shared.GetByName("Pick Your Poison")!;
        var lines = PrintedLines.Of(card);
        var line = lines.Single(l => l.IsModal);
        var key = (card.Name, line.Number, OpponentWordings.EachOpponent);
        var first = ThreeSeatTable.Proofs()[key].Single(proof => proof.Modes.SequenceEqual([1]));
        var claims = new[] { first with { Modes = [1, 2, 3] } }.ToLookup(_ => key);

        Action overclaim = () => ThreeSeatTable.RowsOf(card.Name, line, claims, new ModalProofReplay(), lines).Single();
        overclaim.Should().Throw<InvalidOperationException>()
            .WithMessage("*Pick Your Poison*did not resolve mode(s) 2, 3 at 3 seats*");
    }

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    public void TheTable_IsCurrent()
    {
        var rows = ThreeSeatTable.Rows();
        foreach (var w in OpponentWording.All)
        {
            var of = rows.Where(r => r.Wording == w).ToList();
            output.WriteLine($"THREE SEATS {OpponentWording.Name(w)}: {of.Select(r => r.Card).Distinct().Count()} cards, " +
                $"{of.Count} lines, {of.Count(r => r.Tests.Count > 0)} proved");
        }
        output.WriteLine($"THREE SEATS all: {rows.Select(r => r.Card).Distinct().Count()} cards");

        var text = ThreeSeatTable.Text(rows);
        var path = Path.Combine(Here(), "..", "..", ThreeSeatTable.RepoPath);
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_THREE_SEAT_TABLE") == "1")
        {
            File.WriteAllText(path, text);
            RemoveProvedLines(rows);
            return;
        }
        var expected = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
        var gone = expected.Split('\n').Except(text.Split('\n')).ToList();
        var added = text.Split('\n').Except(expected.Split('\n')).ToList();
        foreach (var l in gone.Take(40)) output.WriteLine($"expected: {l}");
        foreach (var l in added.Take(40)) output.WriteLine($"actual:   {l}");
        (gone.Count + added.Count).Should().Be(0,
            $"{ThreeSeatTable.FileName} must match the card data, the implemented names and the three-seat proofs; " +
            GeneratedTables.HowToRegenerate("seats"));
    }

    /// <summary>The regeneration takes out of <see cref="UnprovedThreeSeatLines"/>
    /// the lines that are proved or gone (#5085). A new unproved line needs its
    /// issue, so nothing is added.</summary>
    private static void RemoveProvedLines(IEnumerable<ThreeSeatTable.Row> rows)
    {
        var path = Path.Combine(Here(), "UnprovedThreeSeatLines.cs");
        var source = File.ReadAllText(path);
        var left = source;
        foreach (var (wording, list) in UnprovedThreeSeatLines.Listed)
        {
            var unproved = rows.Where(r => r.Wording == wording && r.Tests.Count == 0).Select(r => r.Key).ToHashSet();
            left = GeneratedTables.WithoutEntries(left, wording.ToString(), list.Keys.Where(k => !unproved.Contains(k)).ToList());
        }
        if (left != source) File.WriteAllText(path, left);
    }

    [Fact]
    public void EveryProof_NamesARowOfTheTable()
    {
        var known = ThreeSeatTable.Rows().Select(r => (r.Card, r.Line, r.Wording)).ToHashSet();
        ThreeSeatTable.Proofs().Select(g => g.Key).Where(k => !known.Contains(k))
            .Select(k => $"{k.Card} line {k.Line} ({OpponentWording.Name(k.Wording)})")
            .Should().BeEmpty("a three-seat proof must name a line of an implemented card and the wording that line uses");
    }

    public static TheoryData<OpponentWordings> ListedWordings() => new(UnprovedThreeSeatLines.Listed.Keys);

    /// <summary>"Each opponent" (#4812), "target opponent" (#4813), "each
    /// player" (#4814) and "an opponent" (#4815): every line is proved or
    /// names the open issue that says why not.</summary>
    [Theory]
    [MemberData(nameof(ListedWordings))]
    public void EveryLineOfAListedWording_IsProved_OrListedWithAnIssue(OpponentWordings wording)
    {
        var name = OpponentWording.Name(wording);
        var unproved = ThreeSeatTable.Rows()
            .Where(r => r.Wording == wording && r.Tests.Count == 0)
            .Select(r => r.Key).ToList();
        var list = UnprovedThreeSeatLines.Listed[wording];
        var listed = list.Keys.ToList();

        unproved.Except(listed).Should().BeEmpty(
            $"a \"{name}\" line with no three-seat proof must be listed in UnprovedThreeSeatLines with the open issue that says why (Card|Line)");
        listed.Except(unproved).Should().BeEmpty(
            $"these lines are proved (or do not exist) now: remove them from UnprovedThreeSeatLines, it only shrinks; {GeneratedTables.HowToRegenerate("seats")}");
        listed.Should().Equal(listed.OrderBy(k => k, StringComparer.Ordinal), "one entry per line, sorted, so parallel edits merge");
        list.Where(e => e.Value <= 0).Select(e => e.Key)
            .Should().BeEmpty("every unproved line names its issue");
    }

    /// <summary>#4869 — the unproved rows per wording, read from the table
    /// here and on main: the number only falls, and no number is checked in.
    /// "Each opponent", "target opponent", "each player" and "an opponent"
    /// have their own lists, with an issue per line.</summary>
    [Fact]
    public void TheUnprovedCount_OnlyFalls()
    {
        var listed = UnprovedThreeSeatLines.Listed.Keys.Select(OpponentWording.Name).ToHashSet();

        Ratchet.Rises("three-seat-unproved", tree =>
                // A base from before #4817 has the table at its former place.
                Ratchet.Rows(tree.Read(ThreeSeatTable.RepoPath) ?? tree.Read(ThreeSeatTable.FormerRepoPath))
                    .Skip(1)
                    .Where(r => r[3] == "-" && !listed.Contains(r[2]))
                    .GroupBy(r => r[2])
                    .ToDictionary(g => g.Key, g => g.Count()))
            .Should().BeEmpty(
                "the unproved rows of a wording only fall: a new card that names opponents needs its three-seat proof");
    }

    [Theory]
    [InlineData("Whenever you gain life, each opponent loses 1 life.", OpponentWordings.EachOpponent)]
    [InlineData("At the beginning of each opponent's upkeep, that player sacrifices a creature.", OpponentWordings.EachOpponent)]
    [InlineData("Target opponent discards a card.", OpponentWordings.TargetOpponent)]
    [InlineData("Each player draws a card.", OpponentWordings.EachPlayer)]
    [InlineData("Exile all opponents' graveyards.", OpponentWordings.AnOpponent)]
    [InlineData("Destroy target creature an opponent controls.", OpponentWordings.AnOpponent)]
    [InlineData("Each opponent loses 1 life for each creature your opponents control.", OpponentWordings.EachOpponent | OpponentWordings.AnOpponent)]
    [InlineData("This creature can't be blocked as long as defending player controls an Island.", OpponentWordings.DefendingPlayer)]
    [InlineData("Swampwalk (This creature can't be blocked as long as defending player controls a Swamp.)", OpponentWordings.None)]
    [InlineData("Draw a card.", OpponentWordings.None)]
    public void ALine_IsClassifiedByItsWording(string line, OpponentWordings expected) =>
        OpponentWording.Of(line).Should().Be(expected);
}
