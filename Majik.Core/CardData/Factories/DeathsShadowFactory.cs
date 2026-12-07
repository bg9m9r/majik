using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Death's Shadow (Worldwake / Modern Horizons 2
/// reprint).
///
/// Creature — Avatar, {B}
/// Oracle text: "Death's Shadow gets -X/-X, where X is your life total."
///
/// ## Implementation
///
/// CR 613.4c — "gets -X/-X" is a static ability that modifies power and
/// toughness (layer 7c), not a characteristic-defining one (CR 604.3a), so it
/// is declared as the card's <see cref="PowerToughnessModifier"/> (#4476):
/// an effect that sets base power and toughness (7b) keeps it, a switch (7d)
/// swaps the reduced values, losing all abilities leaves a 13/13, and a copy
/// has it. Off the battlefield the card is its printed 13/13.
///
/// X is not clamped from above: at 20 life it is -7/-7 and a pump counts from
/// there (the 0-toughness state-based action, CR 704.5f, puts it into the
/// graveyard). A negative life total gives X = 0 (CR 107.1b).
/// </summary>
[CardName("Death's Shadow")]
public static class DeathsShadowFactory
{
    public const string CardName = "Death's Shadow";
    public const string Cost = "{B}";
    public const int PrintedPower = 13;
    public const int PrintedToughness = 13;

    private static readonly PowerToughnessModifier LessLifeTotal =
        PowerToughnessModifier.Each(ctx => -Math.Max(0, ctx.You.LifeTotal));

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            CardName,
            Cost,
            power: PrintedPower,
            toughness: PrintedToughness,
            subtypes: new[] { CardSubtype.Avatar });
        card.DefinePowerToughnessModifier(LessLifeTotal);
        card.SetOwner(owner);
        card.SetController(owner);

        return card;
    }
}
