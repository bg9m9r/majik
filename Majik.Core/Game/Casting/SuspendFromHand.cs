using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 702.62a / 116.2f — suspending a card is a special action, not a cast:
/// the one judge of whether it can be taken, for the offer and for the action.
/// </summary>
internal static class SuspendFromHand
{
    /// <summary>
    /// Why <paramref name="caster"/> can't suspend <paramref name="card"/>
    /// now, or null. "Any time you could cast that card": the card's timing
    /// and the "can't cast" effects. Targets are chosen when it is cast, so
    /// they are not judged, and a card with no mana cost can be suspended.
    /// The suspend cost is no spell's, so mana restricted to spells (Cavern
    /// of Souls) does not pay it (CR 106.4).
    /// </summary>
    public static string? WhyNot(
        ICard card, Player caster, SuspendAlternativeCost suspend, GameContext ctx, ManaAvailability mana)
    {
        if (!suspend.CanCastFor(card, caster)) return $"Cannot suspend {card.Name} from {card.Zone} (CR 702.62a).";
        if (ctx.CurrentPhase is { } step
            && Rules.ActionValidator.WhyCantCastNow(card, caster,
                Rules.ActivationLegality.SorceryWindow(ctx, caster), step) is { } now)
        {
            return $"Cannot suspend {card.Name}: {now}";
        }
        if (Rules.ActionValidator.WhyCantBeginToCast(card, caster, alternative: suspend) is { } why) return why;
        return mana.CanPayWithAnySource(suspend.AlternativeManaCost, ManaSpendContext.None, card)
            ? null
            : $"{card.Name} can't be suspended: its suspend cost {suspend.AlternativeManaCost} cannot be paid.";
    }
}
