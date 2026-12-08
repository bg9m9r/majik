using Majik.Core.CardData;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// The cards the families of whole printed lines read: every card with a
/// definition, and every card without one that the printed zone abilities'
/// family plays (#5068), whose other lines those families then play too.
/// </summary>
public static class FamilyCards
{
    private static readonly Lazy<IReadOnlyList<CardEntity>> All = new(() => CardRecords.CardsWithADefinition()
        .Concat(PrintedZoneAbilityLinesInAGameTests.PlayedCards
            .Where(name => !EmbeddedCardRepository.HasFactory(name))
            .Select(name => EmbeddedCardRepository.Shared.GetByName(name)!))
        .ToList());

    public static IReadOnlyList<CardEntity> Rows() => All.Value;
}
