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

    [Fact]
    public void EveryMeldRowIsTiedToItsPair_AndTheResultIsAFaceOfNoCard()
    {
        var rows = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue).ToArray();
        var meld = rows.Where(row => row.Layout == "meld").ToArray();

        meld.Where(row => row.Print.Meld is null).Select(row => row.Name).Should().BeEmpty();
        rows.Except(meld).Where(row => row.Print.Meld is not null).Select(row => row.Name).Should().BeEmpty();
        var pairs = meld.GroupBy(row => row.Print.Meld!).ToArray();
        pairs.Should().HaveCountGreaterThanOrEqualTo(7);
        foreach (var pair in pairs)
        {
            var (instructs, partner, result) = pair.Key;
            pair.Select(row => row.Name).Should().BeEquivalentTo([instructs, partner, result]);
            // CR 712.4: the melded permanent's card has no mana cost; each of the three prints one face.
            pair.Single(row => row.Name == result).ManaCost.Should().BeNullOrEmpty();
            foreach (var row in pair)
                row.Print.Faces.Should().ContainSingle().Which.Printed.Name.Should().Be(row.Name);
        }
        pairs.Select(pair => pair.Key).Should().Contain(
            new MeldPair("Hanweir Battlements", "Hanweir Garrison", "Hanweir, the Writhing Township"));
    }
}
