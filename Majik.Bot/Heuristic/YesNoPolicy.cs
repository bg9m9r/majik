using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Heuristic;

/// <summary>
/// #5179 — the bot's one answer to a yes or no, from what the question carries:
/// its words, its intent, the card it names and the game it is shown. Every
/// prompt method of <see cref="BotPlayerAgent"/> and of the search's
/// <see cref="Search.SearchAgent"/> that asks yes or no ends here, so the
/// answer does not depend on which method the engine called. A cost offered
/// with its <see cref="PaymentOffer"/> is weighed by
/// <see cref="PaymentOfferPolicy"/> instead.
/// </summary>
internal static class YesNoPolicy
{
    /// <summary>Whether <paramref name="self"/> says yes: never to a life
    /// payment that loses the game, never to a cascade into a spell that does
    /// nothing, and otherwise by <paramref name="intent"/>.</summary>
    public static bool Accepts(
        Player self, GameContext? view, string question, BotIntent intent, string? sourceName) =>
        // CR 119.4 / 704.5a — a "pay N life" offer that would take the bot to
        // 0 or less loses the game.
        !BotLifePolicy.RefusesOffer(self, question)
        && !DeclinesEmptyCascade(self, view, question, sourceName)
        && BaselineAnswers.YesByIntent(intent);

    /// <summary>The same answer to a yes or no asked as a <see cref="ChoiceRequest"/>.
    /// A reflexive trade is weighed by <see cref="SacrificeTradePolicy"/>, which
    /// reads what is given up and what the trigger could target.</summary>
    public static IReadOnlyList<object> Answer(Player self, GameContext? view, ChoiceRequest request)
    {
        var yes = request.Trade is { } trade
            ? SacrificeTradePolicy.AcceptsTrade(view, trade)
            : Accepts(self, view, request.Description, request.Intent, sourceName: null);
        if (!yes) return Array.Empty<object>();
        return request.Candidates is { Count: > 0 } candidates ? new[] { candidates[0] } : new object[] { true };
    }

    /// <summary>
    /// #4318 / CR 702.85a — "you may cast that card": the bot does not cast the
    /// card a cascade found when its effect is empty now (Living End with no
    /// creature anywhere). The card is in exile, found by the name the prompt gives.
    /// </summary>
    private static bool DeclinesEmptyCascade(Player self, GameContext? view, string question, string? cardName)
    {
        if (view is null || cardName is null || !question.StartsWith("Cascade: cast ", StringComparison.Ordinal)) return false;
        var card = self.Zones.Exile.GetCards().FirstOrDefault(c => c.Name == cardName);
        return card is not null && Search.EmptySpellRule.DoesNothing(view, self, card, free: true);
    }
}
