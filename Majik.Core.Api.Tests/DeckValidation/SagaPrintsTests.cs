using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Sagas;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>#5540. Every card of the pool with a Saga face (the saga layout, and a transform card's front or
/// back) builds from its printed definition with the characteristics and the chapters the card data prints
/// (CR 714). A chapter the grammar cannot read is on the card as unread and refuses it; none is dropped.</summary>
[Trait("Category", "Guard")]
public sealed partial class SagaPrintsTests(ITestOutputHelper output)
{
    // The card data's own words, read here without the engine's line splitter.
    [GeneratedRegex(@"^([IVX]+(?:, [IVX]+)*) — ", RegexOptions.Multiline)]
    private static partial Regex ChapterLine();

    [GeneratedRegex(@"Sacrifice after ([IVX]+)\.")]
    private static partial Regex SacrificeAfter();

    private static readonly string[] Roman = ["I", "II", "III", "IV", "V", "VI"];

    // #5541: "is all colors" is not built yet. A Saga's creature back, not a Saga face.
    private const string ColourNotBuilt = "The Kami War // O-Kagachi Made Manifest: O-Kagachi Made Manifest: colours";

    [Fact]
    public void EverySagaFaceBuildsItsPrintedChapters()
    {
        using var game = new TestGame();
        var rows = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => row.Print.Faces.Any(IsSaga)).ToArray();
        rows.Count(row => row.Layout == "saga").Should().BeGreaterThanOrEqualTo(194);
        rows.Count(row => row.Layout == "transform").Should().BeGreaterThanOrEqualTo(43);

        var wrong = new List<string>();
        var (faces, lines, read, whole) = (0, 0, 0, 0);
        foreach (var row in rows)
        {
            void Check(bool holds, string what)
            {
                if (!holds) wrong.Add($"{row.Name}: {what}");
            }

            try
            {
                var card = (Card)DefinitionBuild.Build(row.Print, game.Alice);
                var structure = PrintedStructure.Compare(row, card, game.Alice);
                wrong.AddRange(structure.Differences.Select(d => $"{row.Name}: {d}"));
                wrong.AddRange(structure.FacesNotBuilt.Select(f => $"{row.Name}: no face {f}"));

                var allRead = true;
                for (var ordinal = 0; ordinal < card.PrintedDefinition!.Faces.Count; ordinal++)
                {
                    var face = card.PrintedDefinition.Faces[ordinal];
                    if (!IsSaga(face)) continue;
                    var text = face.Printed.OracleText!;
                    var printed = ChapterLine().Matches(text)
                        .Select(m => m.Groups[1].Value.Split(", ").Select(Number).ToArray()).ToArray();
                    var data = face.Abilities.OfType<ChapterDef>().ToArray();
                    faces++;
                    lines += data.Length;
                    read += data.Count(line => line.Effect is not null);
                    allRead &= data.All(line => line.Effect is not null);

                    Check(data.Select(line => string.Join(",", line.Chapters))
                        .SequenceEqual(printed.Select(numbers => string.Join(",", numbers))), "chapter lines differ");
                    var final = SacrificeAfter().Match(text) is { Success: true } reminder
                        ? Number(reminder.Groups[1].Value) : printed.SelectMany(n => n).Max();
                    Check(face.FinalChapter == final, $"final chapter {face.FinalChapter}, printed {final}");
                    var abilities = card.PrintedAbilitiesOnFace(ordinal).ToArray();
                    var onCard = abilities.Select(ability => ability switch
                    {
                        ITriggeredAbility { Condition: SagaChapter chapter } => chapter.Number,
                        UnreadSagaChapter unread => unread.Number,
                        _ => 0,
                    }).Where(number => number > 0);
                    Check(onCard.SequenceEqual(printed.SelectMany(n => n)), "chapter abilities differ");
                    // A card built as a sorcery (Esper Origins, a Saga back) can run none of its chapters.
                    Check(abilities.OfType<UnreadSagaChapter>().Count()
                        == data.Where(line => line.Effect is null || card is not Permanent).Sum(line => line.Chapters.Count),
                        "unread chapters differ");
                    var printsReadAhead = text.Split('\n').Any(l => l.StartsWith("Read ahead", StringComparison.Ordinal));
                    Check(abilities.OfType<ReadAhead>().Any() == printsReadAhead, "read ahead differs");
                    // Refused until every entry can ask for the chapter (#4801).
                    if (printsReadAhead)
                        Check(!CardImplementation.IsImplementedInFull(card, out var why) && why!.Contains("#4801", StringComparison.Ordinal),
                            "read ahead is not refused");
                }
                if (allRead) whole++;
                else Check(!CardImplementation.IsImplementedInFull(card, out _), "an unread chapter did not refuse the card");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                wrong.Add($"{row.Name}: {e.GetType().Name}: {e.Message}");
            }
        }

        output.WriteLine($"{rows.Length} cards, {faces} Saga faces, {lines} chapter lines, {read} read, {whole} cards with every chapter read");
        var withFactory = rows.Where(row => ImplementedCardNames.HasRealFactory(row.Name)
            || ImplementedCardNames.HasRealFactory(row.Name.Split(" // ")[0])).Select(row => row.Name).Order().ToArray();
        output.WriteLine($"with a factory ({withFactory.Length}): {string.Join("; ", withFactory)}");
        output.WriteLine($"with hand-written chapter bodies: {string.Join("; ", SagaBinder.LegacyBodyNames)}");
        wrong.RemoveAll(difference => difference.StartsWith(ColourNotBuilt, StringComparison.Ordinal))
            .Should().Be(1, "remove the exception with #5541");
        wrong.Should().BeEmpty();
    }

    private static bool IsSaga(FaceDef face) => face.Printed.Subtypes.Contains(CardSubtype.Saga);

    private static int Number(string symbol) => Array.IndexOf(Roman, symbol) + 1;
}
