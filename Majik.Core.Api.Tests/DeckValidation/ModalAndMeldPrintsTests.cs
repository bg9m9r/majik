using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Definitions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>#5538. Every modal double-faced and meld row of the pool builds from its printed definition,
/// with the characteristics the card data prints for each face (line 0's comparison).</summary>
[Trait("Category", "Guard")]
public sealed class ModalAndMeldPrintsTests
{
    [Theory]
    [InlineData("modal_dfc", 98)]
    [InlineData("meld", 21)]
    public void EveryRowBuildsItsPrintedFaces(string layout, int atLeast)
    {
        using var game = new TestGame();
        var rows = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => row.Layout == layout).ToArray();
        rows.Length.Should().BeGreaterThanOrEqualTo(atLeast);

        var wrong = new List<string>();
        foreach (var row in rows)
        {
            try
            {
                var result = PrintedStructure.Compare(row, DefinitionBuild.Build(row.Print, game.Alice), game.Alice);
                wrong.AddRange(result.Differences.Select(d => $"{row.Name}: {d}"));
                wrong.AddRange(result.FacesNotBuilt.Select(f => $"{row.Name}: no face {f}"));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                wrong.Add($"{row.Name}: {e.GetType().Name}: {e.Message}");
            }
        }

        wrong.Should().BeEmpty();
    }
}
