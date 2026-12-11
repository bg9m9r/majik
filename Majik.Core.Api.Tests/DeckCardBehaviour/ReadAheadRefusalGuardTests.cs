using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class ReadAheadRefusalGuardTests
{
    [Fact]
    public void EveryPoolCardPrintingOrGrantingReadAheadIsRefusedBeforeProof()
    {
        var repo = Majik.Core.CardData.EmbeddedCardRepository.Shared;
        var names = repo.Search(null, false, int.MaxValue).Where(c =>
            c.OracleText?.Contains("read ahead", StringComparison.OrdinalIgnoreCase) == true ||
            c.Print?.Faces.Any(f => f.Printed.OracleText?.Contains("read ahead", StringComparison.OrdinalIgnoreCase) == true) == true)
            .Select(c => c.Name).ToArray();
        names.Should().NotBeEmpty();
        var gaps = Majik.Core.CardData.UnimplementedCards.Lines.Where(p => p.Value.Issue == 4801);
        gaps.Select(p => p.Key).Should().BeEquivalentTo(names);
        var refused = CardPlayability.RefusedIn(names, repo);
        refused.Select(r => r.Name).Should().BeEquivalentTo(names);
        refused.Should().OnlyContain(r => r.Reason.Contains("#4801"));
    }
}
