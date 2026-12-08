using FluentAssertions;
using Majik.Console.Commands;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>#4632 — the report of what a seed refresh changes.</summary>
public class SeedDiffTests
{
    private static CardSeedRow Card(string name, string? oracleId, string text = "Flying") => new()
    {
        Name = name,
        OracleId = oracleId,
        OracleText = text,
        TypeLine = "Creature — Bird",
        ManaCost = "{W}",
        Power = "1",
        Toughness = "1",
        Layout = oracleId is null ? null : "normal",
        Legalities = oracleId is null ? null : Formats(("modern", "legal"), ("legacy", "legal")),
        FirstSet = "tst",
        FirstReleased = "2024-01-01",
    };

    private static Dictionary<string, string> Formats(params (string Format, string Status)[] entries) =>
        entries.ToDictionary(e => e.Format, e => e.Status);

    private static SeedDiff Diff(IReadOnlyList<CardSeedRow> before, IReadOnlyList<CardSeedRow> after) =>
        SeedDiff.Compare(before, after, name => name.StartsWith("Made ", StringComparison.Ordinal));

    [Fact]
    public void ARenamedCardIsOneChangedRow_NotARemovalAndAnAddition()
    {
        var diff = Diff([Card("Old Name", "o-1")], [Card("New Name", "o-1")]);

        diff.Added.Should().BeEmpty();
        diff.Removed.Should().BeEmpty();
        diff.Changes.Should().ContainSingle().Which.Field.Should().Be("name");
        diff.ToMarkdown().Should().Contain("## Renamed (1)");
    }

    [Fact]
    public void TwoRowsOfOneOracleId_AreMatchedByName()
    {
        CardSeedRow[] rows = [Card("Bird", "o-1"), Card("Bird // Bird", "o-1")];

        var diff = Diff(rows, [rows[1] with { }, rows[0] with { }]);

        diff.Added.Should().BeEmpty();
        diff.Removed.Should().BeEmpty();
        diff.Changes.Should().BeEmpty();
    }

    [Fact]
    public void AddedCardsAreGroupedByFirstSet_OldestFirst_AndRemovedAreListed()
    {
        var diff = Diff(
            [Card("Gone", "o-gone")],
            [
                Card("Later", "o-2") with { FirstSet = "bbb", FirstReleased = "2026-05-01" },
                Card("Sooner", "o-3") with { FirstSet = "zzz", FirstReleased = "2026-01-01" },
            ]);

        var markdown = diff.ToMarkdown();

        markdown.IndexOf("### zzz (2026-01-01): 1", StringComparison.Ordinal)
            .Should().BePositive()
            .And.BeLessThan(markdown.IndexOf("### bbb (2026-05-01): 1", StringComparison.Ordinal));
        markdown.Should().Contain("## Removed (1)").And.Contain("- Gone");
        diff.ToTsv().Should().Contain("removed\tGone\to-gone").And.Contain("added\tLater\to-2\tbbb");
    }

    [Fact]
    public void ChangedText_IsSplitByImplemented_WithAWordDiff()
    {
        var diff = Diff(
            [Card("Made Bird", "o-1", "Flying\nYou draw a card."), Card("Raw Bird", "o-2", "Reach")],
            [Card("Made Bird", "o-1", "Flying\nYou draw two cards."), Card("Raw Bird", "o-2", "Trample")]);

        var markdown = diff.ToMarkdown();

        markdown.Should().Contain("implemented cards (re-check) (1)\n\n### Made Bird");
        markdown.Should().Contain("other cards (1)\n\n### Raw Bird");
        markdown.Should().Contain("Flying\nYou draw [-a card.-] {+two cards.+}");
        diff.ToTsv().Should().Contain(
            "changed\tMade Bird\to-1\ttst\tyes\toracle text\tFlying\\nYou draw a card.\tFlying\\nYou draw two cards.");
    }

    [Fact]
    public void ChangedPrintedFieldsLayoutAndLegality_AreEachReported()
    {
        var old = Card("Bird", "o-1") with { Loyalty = 3 };
        var diff = Diff([old],
        [
            old with
            {
                TypeLine = "Creature — Spirit", ManaCost = "{1}{W}", Power = "2",
                Toughness = "3", Loyalty = 4, Layout = "saga",
                // Penny is no format a game is played in, so it is not reported.
                Legalities = Formats(("modern", "banned"), ("legacy", "legal"), ("penny", "legal")),
            },
        ]);

        diff.Changes.Select(c => c.Field).Should().Equal(
            "type line", "mana cost", "power", "toughness", "loyalty", "layout", "legality (modern)");
        diff.ToMarkdown().Should().Contain("loyalty or layout (6)").And.Contain("## Changed legality (1)");
    }

    [Fact]
    public void FaceTextIsCompared()
    {
        var old = Card("Front // Back", "o-1") with
        {
            OracleText = null,
            Faces = [new CardEntityFace("Front", OracleText: "Flying"), new CardEntityFace("Back", OracleText: "Reach")],
        };

        var diff = Diff([old],
            [old with { Faces = [old.Faces![0], new CardEntityFace("Back", OracleText: "Trample")] }]);

        diff.Changes.Should().ContainSingle().Which.Field.Should().Be("oracle text");
    }

    [Fact]
    public void ASeedWrittenBeforeTheOracleId_IsMatchedByName()
    {
        // Such a seed held no legalities, no layout, and no face text.
        var diff = Diff(
            [Card("Bird", null), Card("Front // Back", null) with { OracleText = null }],
            [
                Card("Bird", "o-1") with { Legalities = Formats(("modern", "banned")) },
                Card("Front // Back", "o-2") with
                {
                    OracleText = null,
                    Faces = [new CardEntityFace("Front", OracleText: "Flying")],
                },
            ]);

        diff.Added.Should().BeEmpty();
        diff.Removed.Should().BeEmpty();
        diff.Changes.Should().BeEmpty();
        diff.LegalityNotCompared.Should().Be(2);
        diff.ToMarkdown().Should().Contain("Not compared for 2 cards");
        diff.TextNotCompared.Should().Equal("Front // Back");
        diff.ToMarkdown().Should().Contain("## Text not compared (1)");
    }
}
