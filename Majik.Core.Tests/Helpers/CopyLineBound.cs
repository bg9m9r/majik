using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;

namespace Majik.Core.Tests.Helpers;

/// <summary>A factory-built card with its "enter as a copy" line bound from its
/// printed text, as a game builds it.</summary>
internal static class CopyLineBound
{
    public static T Bound<T>(this T card, ReplacementBus replacements, ContinuousEffectsService effects)
        where T : Permanent
    {
        EntersAsCopyBinder.Bind(card, EmbeddedCardRepository.Shared.GetByName(card.Name)!, replacements, effects);
        return card;
    }
}
