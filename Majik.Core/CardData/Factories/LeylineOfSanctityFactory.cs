using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Rules;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Leyline of Sanctity — {2}{W}{W} Enchantment.
///   "If this card is in your opening hand, you may begin the game with it on
///    the battlefield.
///    You have hexproof."
///
/// The opening hand line is the marker <see cref="OpeningHandLeylineAlternativeCost"/>
/// reads (CR 103.6). Hexproof (CR 702.11) is its controller's while it is on
/// the battlefield.
/// </summary>
[CardName("Leyline of Sanctity")]
public static class LeylineOfSanctityFactory
{
    public const string CardName = "Leyline of Sanctity";
    public const string PrintedManaCost = "{2}{W}{W}";

    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.WhileOnBattlefield(card, static (card, _) =>
        {
            PlayerStaticAbilities.AddHexproof(card, CardBuildContext.ControllerOf(card));
            return () => PlayerStaticAbilities.RemoveHexproof(card);
        });
        return card;
    }

    /// <summary>The card with no game: nobody has hexproof from it.</summary>
    public static Enchantment Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(CardName, PrintedManaCost, supertypes: null, subtypes: null);
        card.SetOwner(owner);
        card.SetController(owner);
        card.AddAbility(new KeywordAbility(OpeningHandLeylineAlternativeCost.LeylineKeyword, card, owner));
        return card;
    }
}
