using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Anointed Procession (Amonkhet, {3}{W}).
///
/// Enchantment. Oracle text:
///   "If an effect would create one or more tokens under your control,
///    it creates twice that many of those tokens instead."
///
/// A CR 614.1a replacement of <see cref="TokenCreationIntent"/>, the same
/// <see cref="TokenDoublerReplacement"/> as Parallel Lives.
/// </summary>
[CardName("Anointed Procession")]
public static class AnointedProcessionFactory
{
    public const string CardName = "Anointed Procession";
    public const string Cost = "{3}{W}";

    /// <summary>The card outside a game: no replacement bus to hold it on.</summary>
    public static Enchantment Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(CardName, Cost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>The real game's build (#4006).</summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return TokenDoublerReplacement.OfItsController(ctx, Create(ctx.Owner));
    }
}
