using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;

namespace Majik.Core.Tests.CardText;

/// <summary>
/// L7 (#5377, line-shape proof design 6.3) - the one splitter of printed text: a paragraph is a line with its reminder text
/// removed, a modal paragraph is one line with a header and modes (CR 700.2), and a line carries the section its layout gives
/// it (levelers CR 711, Classes CR 716, Sagas CR 714, Cases CR 719, per-mode costs, as of Spree).
/// </summary>
[Trait("Category", "Guard")]
public sealed class LineSplitterTests
{
    private static PrintedLine Single(string card, int number) =>
        PrintedLines.Of(EmbeddedCardRepository.Shared.GetByName(card) ?? throw new InvalidOperationException(card + " is not in the pool"))
            .Single(l => l.Number == number);

    private static IReadOnlyList<PrintedLine> Of(string card) =>
        PrintedLines.Of(EmbeddedCardRepository.Shared.GetByName(card) ?? throw new InvalidOperationException(card + " is not in the pool"));

    [Fact]
    public void AModalSpell_IsOneLine_WithAHeaderAndItsModes()
    {
        var lines = Of("Cryptic Command");

        lines.Should().HaveCount(2, "line 0 and one modal line");
        var modal = lines[1];
        modal.Number.Should().Be(1);
        modal.IsModal.Should().BeTrue();
        modal.Parts.Should().HaveCount(5);
        modal.Parts[0].Text.Should().Be("Choose two —");
        modal.Parts[0].Section.Should().Be(LineSection.None);
        modal.Parts.Skip(1).Select(p => p.Section).Should().Equal(
            new LineSection(SectionKind.Mode, "1"), new LineSection(SectionKind.Mode, "2"),
            new LineSection(SectionKind.Mode, "3"), new LineSection(SectionKind.Mode, "4"));
        modal.Parts[1].Text.Should().Be("• Counter target spell.");
        modal.Text.Should().StartWith("Choose two — • Counter target spell. • Return target permanent");
    }

    [Fact]
    public void AModalAbility_KeepsItsLineBesideTheOthers_AndTheNumbersFollowTheLines()
    {
        // Haste, then "When this creature enters, choose one —" with three modes: three lines.
        var lines = Of("Charming Scoundrel");

        lines.Select(l => l.Number).Should().Equal(0, 1, 2);
        lines[1].Text.Should().Be("Haste");
        lines[2].IsModal.Should().BeTrue();
        lines[2].Parts.Should().HaveCount(4);
    }

    [Fact]
    public void ALevelersLinesCarryTheirBand_SoTheTwoFlyingLinesDiffer()
    {
        var lines = Of("Coralhelm Commander");

        lines.Select(l => (l.Text, l.Section)).Should().Equal(
            (lines[0].Text, LineSection.None),
            ("Level up {1}", LineSection.None),
            ("LEVEL 2-3", new LineSection(SectionKind.LevelBand, "2-3")),
            ("3/3", new LineSection(SectionKind.LevelBand, "2-3")),
            ("Flying", new LineSection(SectionKind.LevelBand, "2-3")),
            ("LEVEL 4+", new LineSection(SectionKind.LevelBand, "4+")),
            ("4/4", new LineSection(SectionKind.LevelBand, "4+")),
            ("Flying", new LineSection(SectionKind.LevelBand, "4+")),
            ("Other Merfolk creatures you control get +1/+1.", new LineSection(SectionKind.LevelBand, "4+")));
        lines.Select(l => l.Number).Should().Equal(Enumerable.Range(0, 9), "a section changes no line's number");
    }

    [Fact]
    public void AClassLevelLine_AndTheLinesUnderIt_CarryTheLevel()
    {
        var lines = Of("Wizard Class").Where(l => l.Number > 0).ToList();

        lines.Select(l => (l.Text, l.Section)).Should().Equal(
            ("You have no maximum hand size.", new LineSection(SectionKind.ClassLevel, "1")),
            ("{2}{U}: Level 2", new LineSection(SectionKind.ClassLevel, "2")),
            ("When this Class becomes level 2, draw two cards.", new LineSection(SectionKind.ClassLevel, "2")),
            ("{4}{U}: Level 3", new LineSection(SectionKind.ClassLevel, "3")),
            ("Whenever you draw a card, put a +1/+1 counter on target creature you control.", new LineSection(SectionKind.ClassLevel, "3")));
    }

    [Fact]
    public void ASagaChapter_IsALineWithItsChapterNumbers()
    {
        var lines = Of("The Eldest Reborn").Where(l => l.Number > 0).ToList();

        lines.Select(l => l.Section).Should().Equal(
            new LineSection(SectionKind.Chapter, "I"), new LineSection(SectionKind.Chapter, "II"), new LineSection(SectionKind.Chapter, "III"));
        lines[0].Text.Should().StartWith("I — Each opponent sacrifices");
    }

    [Fact]
    public void APerModeCostLine_CarriesItsCost_AndASpreeSpellIsNotModalText()
    {
        var lines = Of("Final Showdown").Where(l => l.Number > 0).ToList();

        lines.Should().HaveCount(4, "Spree, then one line for each mode");
        lines.Select(l => l.Section).Should().Equal(
            LineSection.None, new LineSection(SectionKind.ModeCost, "{1}"), new LineSection(SectionKind.ModeCost, "{1}"),
            new LineSection(SectionKind.ModeCost, "{3}{W}{W}"));
        lines.Should().OnlyContain(l => !l.IsModal);
    }

    [Fact]
    public void ACasesTwoParts_CarryTheirName()
    {
        var lines = Of("Case of the Locked Hothouse").Where(l => l.Number > 0).ToList();

        lines.Select(l => l.Section).Should().Equal(
            LineSection.None, new LineSection(SectionKind.Case, "To solve"), new LineSection(SectionKind.Case, "Solved"));
    }

    [Fact]
    public void ReminderTextIsRemoved_AndAParagraphOfOnlyReminderTextIsNoLine()
    {
        LineSplitter.Lines("Flying (This creature can't be blocked except by creatures with flying.)\n(Just a reminder.)\nHaste")
            .Select(l => l.Text).Should().Equal("Flying", "Haste");
        LineSplitter.Paragraphs(null).Should().BeEmpty();
        LineSplitter.Paragraphs("  \n ").Should().BeEmpty();
    }

    [Fact]
    public void AKeywordList_IsOneLine()
    {
        LineSplitter.Lines("Flying, first strike, lifelink").Should().ContainSingle().Which.Text.Should().Be("Flying, first strike, lifelink");
    }

    [Fact]
    public void ABulletBelongsToTheParagraphBeforeIt()
    {
        var line = LineSplitter.Lines("Choose one. Activate only as a sorcery.\n• Draw a card.\n• Gain 2 life.\nHaste").First();

        line.Parts.Select(p => p.Text).Should().Equal("Choose one. Activate only as a sorcery.", "• Draw a card.", "• Gain 2 life.");
        LineSplitter.Lines("Choose one —\n• A\n• B\nHaste").Select(l => l.Number).Should().Equal(1, 2);
    }

    [Fact]
    public void AMultiFacedCardWithNoTextOfItsOwn_NumbersItsFacesInOrder_AndNamesTheFace()
    {
        var card = new CardEntity
        {
            Name = "Front // Back",
            ManaCost = "{1}",
            TypeLine = "Creature // Creature",
            Faces =
            [
                new CardEntityFace("Front", TypeLine: "Creature", OracleText: "Flying\nChoose one —\n• A\n• B"),
                new CardEntityFace("Back", TypeLine: "Creature", OracleText: "Haste"),
            ],
        };

        var lines = PrintedLines.Of(card);

        lines.Select(l => (l.Number, l.RecordText)).Should().Equal(
            (0, "{1} Creature // Creature"), (1, "Front: Flying"), (2, "Front: Choose one — • A • B"), (3, "Back: Haste"));
    }

    [Fact]
    public void ThePrintedLinesOfAFusedCard_AreTheCardsOwn()
    {
        PrintedLines.Of(EmbeddedCardRepository.Shared.GetByName("Wear // Tear")!).Select(l => l.RecordText).Skip(1)
            .Should().Equal(PrintedLines.PrintedFaces["Wear // Tear"]);
    }

    [Fact]
    public void ARowOfAModalLine_IsItsHeaderAndEachMode_AndNothingElse()
    {
        var rows = RowNormaliser.Rows(Single("Cryptic Command", 1), ["Cryptic Command"]);

        rows.Select(r => r.Text).Should().Equal(
            "Choose N —", "• Counter target spell.", "• Return target permanent to its owner's hand.",
            "• Tap all creatures your opponents control.", "• Draw a card.");
        rows.Skip(1).Select(r => r.Section.Kind).Should().OnlyContain(k => k == SectionKind.Mode);
    }

    [Fact]
    public void EveryPoolCard_HasLinesNumberedFromZeroWithoutGaps_AndALineHasAtLeastOnePart()
    {
        var wrong = new List<string>();
        foreach (var card in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            var lines = PrintedLines.Of(card);
            if (!lines.Select(l => l.Number).SequenceEqual(Enumerable.Range(0, lines.Count)) || lines.Any(l => l.Parts.Count == 0 || l.Text.Length == 0))
                wrong.Add(card.Name);
        }

        wrong.Should().BeEmpty();
    }
}
