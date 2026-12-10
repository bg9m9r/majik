using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// How a bot picks the graveyard cards a cost exiles
/// (<see cref="BotIntent.GraveyardExileCost"/>: Abhorrent Oculus's "exile six
/// cards from your graveyard", Hostile Desert's land card). Shared by both
/// bots. A creature card is a reanimation target, so non-creature cards go
/// first, then the cheapest; the cards keep their graveyard order otherwise.
/// </summary>
public static class GraveyardExileCostPolicy
{
    /// <summary>The cards in the order a bot gives them up.</summary>
    public static IReadOnlyList<ICard> LeastValuableFirst(IEnumerable<ICard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return cards
            .Select((card, index) => (card, index))
            .OrderBy(t => CurrentTypes.HasType(t.card, CardType.Creature) ? 1 : 0)
            .ThenBy(t => CurrentTypes.HasType(t.card, CardType.Land) ? 0 : Cost(t.card))
            .ThenBy(t => t.index)
            .Select(t => t.card)
            .ToList();
    }

    /// <summary>Answer a graveyard-exile cost prompt: the least valuable
    /// cards, as many as asked.</summary>
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        var candidates = request.Candidates ?? Array.Empty<object>();
        if (!request.Intent.HasAny(BotIntent.GraveyardExileCost) || request.Kind != ChoiceKind.PickN
            || request.Min < 1 || candidates.Count < request.Min || !candidates.All(c => c is ICard))
        {
            answer = Array.Empty<object>();
            return false;
        }
        answer = LeastValuableFirst(candidates.Cast<ICard>()).Take(request.Min).Cast<object>().ToList();
        return true;
    }

    private static int Cost(ICard c)
    {
        try { return ManaCost.Parse(c.ManaCost ?? "").CheapestTotal; }
        catch (FormatException) { return 0; }
        catch (ArgumentException) { return 0; }
    }
}
