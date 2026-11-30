using Majik.Core.CardData;
using Majik.Core.Cards;

namespace Majik.Core.Tests.Helpers;

/// <summary>
/// #3892 — a card built by its factory alone lacks the keywords the card data
/// binds (KeywordBinder: protection, ward, …). A live game builds every card
/// through DeckCardBuilder, which binds them; tests that create a card through
/// its factory call <see cref="With{T}"/> to get the same card.
/// </summary>
public static class PrintedKeywords
{
    private static readonly EmbeddedCardRepository Repo = new();

    public static T With<T>(T card) where T : ICard
    {
        var entity = Repo.GetByName(card.Name)
            ?? throw new InvalidOperationException($"no card data for {card.Name}");
        var controller = card.Controller ?? card.Owner
            ?? throw new InvalidOperationException($"{card.Name} has no owner");
        KeywordBinder.Bind(card, entity, controller);
        return card;
    }
}
