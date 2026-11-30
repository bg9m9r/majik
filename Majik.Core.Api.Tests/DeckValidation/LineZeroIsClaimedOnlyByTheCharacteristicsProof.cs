using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// #4118 — line 0 (a card's characteristics and cost) of every card in the
/// validated decks is claimed only through <see cref="CharacteristicsInAGameTests"/>:
/// the claims are generated from its card list, so a card cannot claim line 0
/// without that proof passing for it. No <see cref="ValidatesAttribute"/> names
/// line 0 of a deck card, and the cards the proof leaves out
/// (<see cref="CharacteristicsInAGameTests.NotYet"/>) are a shrink-only list,
/// each with its item.
/// </summary>
public sealed class LineZeroIsClaimedOnlyByTheCharacteristicsProof
{
    /// <summary>Shrink-only: lower it when a card leaves the list.</summary>
    private const int NotYetAllowance = 2;

    [Fact]
    public void NoHandWrittenLineZeroClaim_OnADeckCard()
    {
        var deckCards = CharacteristicsInAGameTests.AllCards().ToHashSet(StringComparer.Ordinal);
        DeckValidation.Attributed()
            .Where(a => a.Item1.Line == 0 && deckCards.Contains(a.Item1.Card))
            .Select(a => $"{a.Item1.Card}: {a.Test}")
            .Should().BeEmpty("line 0 of a deck card is claimed only by " + CharacteristicsInAGameTests.ProofName);
    }

    [Fact]
    public void EveryDeckCardsLineZero_IsTheProofs_OrListedWithAnItem()
    {
        var proofs = DeckValidation.Proofs();
        foreach (var card in CharacteristicsInAGameTests.AllCards())
        {
            var claimed = proofs[(card, 0)].ToList();
            if (CharacteristicsInAGameTests.NotYet.TryGetValue(card, out var item))
            {
                claimed.Should().BeEmpty($"{card} is not proved yet ({item})");
                item.Should().MatchRegex(@"^#\d+ ", $"{card} names its item");
            }
            else
            {
                claimed.Should().Equal(new[] { CharacteristicsInAGameTests.ProofName }, $"{card}'s line 0 is the proof's");
            }
        }
        CharacteristicsInAGameTests.NotYet.Keys.Should().BeSubsetOf(CharacteristicsInAGameTests.AllCards());
        CharacteristicsInAGameTests.NotYet.Count.Should().BeLessThanOrEqualTo(NotYetAllowance, "the list only shrinks");
    }
}
