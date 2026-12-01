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
                if (hasOther) return false;
                if (offer.AtStake is Land) return true;
                if (offer.AtStake is ICard permanent)
                    return mana <= ManaValue(permanent) + 1;
                return mana <= 1;

            case UnpaidConsequence.OpponentBenefits:
                return !hasOther && mana <= 1;

            case UnpaidConsequence.LoseLife:
                // A card or a little mana rather than a chunk of life; never
                // more life than the loss it avoids.
                if (offer.AtStake is not int lost || (life > 0 && life >= lost)) return false;
                return mana <= 2 && (lost >= 4 || offer.Payer.LifeTotal - lost < 10);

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
