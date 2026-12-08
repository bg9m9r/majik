using Majik.Core.Cards.Types;
using Majik.Core.Cards;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// How a bot answers a <see cref="PaymentOffer"/> on its merits. Shared by the
/// client's bot (<c>BotPlayerAgent</c>) and the engine's built-in
/// <see cref="HeuristicBotAgent"/>. The engine asks only when the payer can
/// pay, so affordability is already settled here.
/// <list type="bullet">
/// <item>Losing the game (a Pact): always pay.</item>
/// <item>A spell countered (Mana Leak, Daze, ward): pay when the card kept is
/// worth the mana: its mana value plus two is at least the mana asked (a
/// card is worth more than one turn's spare mana). An ability: pay up to {2}.</item>
/// <item>A permanent sacrificed (echo, Stasis, Gateway Plaza): pay to keep a
/// land, or a permanent whose mana value plus one is at least the mana asked.</item>
/// <item>A permanent kept by discarding a card (Solitary Confinement): discard
/// while the hand has a card, as the card is built to be kept that way.</item>
/// <item>Life lost unless a card is discarded (Painful Quandary): discard when
/// the hand has two or more cards, or when the loss would take the bot below
/// 10 life; otherwise keep the last card and lose the life.</item>
/// <item>An opponent's benefit (Esper Sentinel's draw): pay {1} or less.</item>
/// <item>A benefit forgone ("you may pay ... If you do"): the effect's intent
/// decides, as before (an upside intent pays, a cost-to-decline does not).</item>
/// </list>
/// A cost with parts other than mana is paid to avoid losing the game; a life
/// part is otherwise paid only while the bot stays at 10 life or more; any
/// other part (a discard, a sacrifice) only to avoid losing the game.
/// </summary>
public static class PaymentOfferPolicy
{
    public static bool ShouldPay(PaymentOffer offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        var mana = offer.Mana.CheapestTotal; // {2/W} as one (CR 107.4e)
        var life = offer.OtherCosts.OfType<Majik.Core.Costs.PayLifeCost>().Sum(c => c.Amount);
        var nonLife = offer.OtherCosts.Any(c => c is not Majik.Core.Costs.PayLifeCost);
        // Other parts the bot is willing to pay outside a lost game.
        var hasOther = nonLife || (life > 0 && offer.Payer.LifeTotal - life < 10);
        // The non-mana part is only discards (Solitary Confinement, Painful Quandary).
        var discards = offer.OtherCosts.Count(c => c is Majik.Core.Costs.IChooseCardToDiscardCost);
        var onlyDiscards = discards > 0 && discards == offer.OtherCosts.Count;
        var hand = offer.Payer.Zones.Hand.Count;

        switch (offer.IfUnpaid)
        {
            case UnpaidConsequence.LoseGame:
                return true;

            case UnpaidConsequence.SpellCountered:
                if (hasOther) return false;
                if (offer.AtStake is Majik.Core.Spells.ISpell spell)
                    return mana <= ManaValue(spell.Card) + 2;
                return mana <= 2;

            case UnpaidConsequence.SacrificePermanent:
                // A permanent kept by a discard: keep it while the hand pays.
                if (onlyDiscards && offer.AtStake is ICard kept)
                    return hand >= discards && mana <= ManaValue(kept) + 1;
                if (hasOther) return false;
                if (offer.AtStake is ICard land && CurrentTypes.HasType(land, CardType.Land)) return true;
                if (offer.AtStake is ICard permanent)
                    return mana <= ManaValue(permanent) + 1;
                return mana <= 1;

            case UnpaidConsequence.OpponentBenefits:
                return !hasOther && mana <= 1;

            case UnpaidConsequence.LoseLife:
                // Life against hand: never more life than the loss it avoids;
                // a discard while the hand can spare a card, or when the loss
                // would take the bot below 10 life.
                if (offer.AtStake is not int lost || (life > 0 && life >= lost) || mana > 2) return false;
                if (offer.Payer.LifeTotal - lost < 10) return true;
                if (onlyDiscards) return hand > discards && lost >= 3;
                return !nonLife && lost >= 4;

            case UnpaidConsequence.ForgoBenefit:
            default:
                if (hasOther) return false;
                return offer.Intent.HasAny(BotIntent.Burn | BotIntent.Buff | BotIntent.Reanimate
                    | BotIntent.Token | BotIntent.Draw | BotIntent.CardAdvantage | BotIntent.Tutor
                    | BotIntent.Removal | BotIntent.Ramp | BotIntent.Heal);
        }
    }

    private static int ManaValue(ICard card)
    {
        try { return ManaCost.Parse(card.ManaCost ?? "").TotalValue; }
        catch (FormatException) { return 0; }
        catch (ArgumentException) { return 0; }
    }
}
