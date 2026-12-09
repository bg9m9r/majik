using Majik.Core.Targeting;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Harbinger of the Seas — {1}{U}{U} Creature — Merfolk Wizard 2/2.
/// "Nonbasic lands are Islands." (CR 305.7, 613.1d), set while it is on the
/// battlefield through the shared <see cref="LandTypeSetting"/>, as Blood Moon.
/// </summary>
[CardName("Harbinger of the Seas")]
public static class HarbingerOfTheSeasFactory
{
    public const string CardName = "Harbinger of the Seas";
    public const string Cost = "{1}{U}{U}";

    private static readonly IReadOnlySet<CardSubtype> IslandOnly =
        new HashSet<CardSubtype> { CardSubtype.Island };

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.WhileOnBattlefield(card, static (card, s) => LandTypeSetting.Apply(
            card, s.Effects, ObjectFilter.Is(CardType.Land) & !ObjectFilter.Is(CardSupertype.Basic), IslandOnly, s.Triggers));
        return card;
    }

    /// <summary>The printed characteristics, with no game.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = new Creature(
            CardName,
            Cost,
            power: 2,
            toughness: 2,
            subtypes: new[] { CardSubtype.Merfolk, CardSubtype.Wizard });
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }
}
