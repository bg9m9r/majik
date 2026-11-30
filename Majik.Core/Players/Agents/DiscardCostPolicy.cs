using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// The one bot policy for the card to discard as a cost ("Discard a card":
/// Psychic Frog, Yawgmoth, Thran Physician, Hazoret the Fervent), shared by
/// both bot agents. A cost discard happens mid-game, so the card given up is
/// the one least likely to matter soon, in this order:
/// <list type="number">
///   <item>a land, when four or more lands are already on the battlefield;</item>
///   <item>the spell that is furthest from castable (mana value above the
///   lands on the battlefield plus two): it will not be cast soon, and a
///   reanimation deck wants it in the graveyard;</item>
///   <item>a land, when the hand holds two or more;</item>
///   <item>the cheapest spell;</item>
///   <item>otherwise the first card.</item>
/// </list>
/// The cleanup discard to hand size (CR 514.1) keeps its own policy.
/// </summary>
public static class DiscardCostPolicy
{
    /// <summary>Answer a cost-discard prompt (<see cref="BotIntent.DiscardCost"/>,
    /// exactly one card, with a <see cref="ChoiceRequest.Chooser"/>). Returns
    /// false for any other request.</summary>
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        var candidates = request.Candidates ?? Array.Empty<object>();
        if (!request.Intent.HasAny(BotIntent.DiscardCost) || request.Chooser is not { } chooser
            || request.Kind != ChoiceKind.PickN || request.Min != 1 || request.Max != 1
            || candidates.Count == 0 || !candidates.All(c => c is ICard))
        {
            answer = Array.Empty<object>();
            return false;
        }
        answer = new object[] { Choose(chooser, candidates.Cast<ICard>().ToList()) };
        return true;
    }

    /// <summary>The card <paramref name="self"/> discards from <paramref name="hand"/>.</summary>
    public static ICard Choose(Player self, IReadOnlyList<ICard> hand)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(hand);
        if (hand.Count == 0) throw new ArgumentException("nothing to discard", nameof(hand));
        var landsInPlay = self.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land));
        var lands = hand.Where(c => c.HasType(CardType.Land)).ToList();
        var spells = hand.Where(c => !c.HasType(CardType.Land)).ToList();

        if (lands.Count > 0 && landsInPlay >= 4) return lands[0];
        var far = spells.Where(c => ManaValue(c) > landsInPlay + 2).OrderByDescending(ManaValue).FirstOrDefault();
        if (far != null) return far;
        if (lands.Count >= 2) return lands[0];
        var cheapest = spells.OrderBy(ManaValue).FirstOrDefault();
        return cheapest ?? hand[0];
    }

    // How much mana the card needs: CheapestTotal reads {2/W} as one (the one-pip rule).
    private static int ManaValue(ICard c) => ManaCost.Parse(c.ManaCost ?? "").CheapestTotal;
}
