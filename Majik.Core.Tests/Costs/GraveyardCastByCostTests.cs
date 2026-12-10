using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Costs;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #5200 — the class: "You may cast this card from your graveyard by [cost] in
/// addition to paying its other costs" over the pool. A wording the reader does
/// not model permits nothing, and is listed here.
/// </summary>
[Trait("Category", "Guard")]
public sealed class GraveyardCastByCostTests
{
    private static readonly IReadOnlySet<string> NotRead = new HashSet<string>
    {
        "Helbrute", // "exiling another creature card from your graveyard"
        "Quilled Greatwurm", // "removing six counters from among creatures you control"
    };

    [Fact]
    public void EveryPoolCardWithTheLine_IsRead_OrListed()
    {
        var cards = new EmbeddedCardRepository().Search(null, implementedOnly: false, limit: int.MaxValue)
            // Jump-start and retrace say it only in reminder text.
            .Where(c => (c.OracleText ?? "").Split('\n').Any(line =>
                line.Contains("You may cast this card from your graveyard by ", StringComparison.Ordinal)
                && !line.Contains('(')
                && line.Contains("in addition to paying its other costs", StringComparison.Ordinal)))
            .ToList();

        cards.Select(c => c.Name).Should().Contain("Demilich");
        cards.Where(c => AdditionalCostSentence.FindGraveyardCast(c.OracleText) is null)
            .Select(c => c.Name).Should().BeEquivalentTo(NotRead);
    }

    [Fact]
    public void Demilich_ExilesFourInstantsAndOrSorceries() =>
        AdditionalCostSentence.FindGraveyardCast(new EmbeddedCardRepository().GetByName("Demilich")!.OracleText)
            .Should().Be("exile four instant and/or sorcery cards from your graveyard");
}
