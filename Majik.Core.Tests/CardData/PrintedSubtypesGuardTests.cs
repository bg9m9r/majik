using System.IO.Compression;
using System.Text.Json;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4128 guard — every subtype printed in the embedded card pool (CR 205.3)
/// must parse to a <see cref="CardSubtype"/>. A card whose subtype list is
/// silently shorter than its printed type line (Badgermole Cub losing Mole)
/// is invisible to "choose a creature type" effects and to every subtype
/// filter. When a new card pool adds a subtype, append it to the enum.
/// </summary>
[Trait("Category", "Guard")]
public class PrintedSubtypesGuardTests
{
    private static IEnumerable<string> TypeLines()
    {
        var asm = typeof(EmbeddedCardRepository).Assembly;
        using var res = asm.GetManifestResourceStream("Majik.Core.CardData.Embedded.modern-cards.json.gz")!;
        using var gz = new GZipStream(res, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gz);
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            if (row.TryGetProperty("typeLine", out var tl) && tl.ValueKind == JsonValueKind.String)
                yield return tl.GetString()!;
        }
    }

    [Fact]
    public void EveryPrintedSubtypeWordParsesToASubtype()
    {
        var dropped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var checkedWords = 0;
        foreach (var line in TypeLines())
        {
            // A multi-faced line is "Front // Back"; each face is "types — subtypes".
            foreach (var face in line.Split(" // "))
            {
                var parts = face.Split(new[] { " — ", " - " }, 2, StringSplitOptions.None);
                if (parts.Length < 2) continue;
                var words = CreatureTypes.Subtypes(parts[1]).ToList();
                var parsed = TypeLineParser.Parse(face).Subtypes;
                foreach (var w in words)
                {
                    checkedWords++;
                    var name = w.Replace("'", "").Replace("’", "").Replace("-", "").Replace(" ", "");
                    if (!Enum.TryParse<CardSubtype>(name, ignoreCase: true, out var st) || !parsed.Contains(st))
                        dropped[w] = dropped.GetValueOrDefault(w) + 1;
                }
                parsed.Count.Should().Be(words.Count, $"every subtype of \"{face}\" must be kept");
            }
        }

        checkedWords.Should().BeGreaterThan(10_000, "the embedded pool was read");
        dropped.Should().BeEmpty("printed subtype words with no CardSubtype value: {0}", string.Join(", ", dropped.Keys));
    }

    [Fact]
    public void BadgerMole_IsTwoSubtypes()
    {
        TypeLineParser.Parse("Creature — Badger Mole").Subtypes
            .Should().Equal(CardSubtype.Badger, CardSubtype.Mole);
    }

    [Fact]
    public void TimeLord_IsOneSubtype()
    {
        TypeLineParser.Parse("Legendary Creature — Time Lord Doctor").Subtypes
            .Should().Equal(CardSubtype.TimeLord, CardSubtype.Doctor);
    }
}
