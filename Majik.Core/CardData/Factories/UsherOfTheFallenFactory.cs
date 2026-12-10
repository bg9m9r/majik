using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Usher of the Fallen (Kaldheim, {W}). Creature —
/// Spirit Warrior 2/1. Oracle text (verified against Scryfall):
///   "Boast — {1}{W}: Create a 1/1 white Human Warrior creature token.
///    (Activate only if this creature attacked this turn and only once each
///    turn.)"
///
/// ## Boast keyword (CR 702.142)
///
/// <see cref="BoastAbility.Build"/> makes the whole ability: cost, effect,
/// "activate only if this creature attacked this turn" and "only once each
/// turn", which Birgi, God of Storytelling raises to twice.
///
/// ## Implemented (v1)
/// - 2/1 Creature — Spirit Warrior at {W}.
/// - Boast — {1}{W}: create a 1/1 white Human Warrior creature token.
/// </summary>
[CardName("Usher of the Fallen")]
public static class UsherOfTheFallenFactory
{
    public const string CardName = "Usher of the Fallen";
    public const string PrintedManaCost = "{W}";
    public const int Power = 2;
    public const int Toughness = 1;
    public const string BoastCost = "{1}{W}";
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            CardName, PrintedManaCost, Power, Toughness,
            subtypes: new[] { CardSubtype.Spirit, CardSubtype.Warrior });
        Permanent source = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.142 — "Boast — {1}{W}: Create a 1/1 white Human Warrior
        // creature token."
        var boastEffect = Effect.WithContext(
            $"{CardName}: Boast — create a 1/1 white Human Warrior creature token",
            rc => CreateHumanWarriorToken(source.Controller ?? owner, ResolvingGame.Zones(rc, null)));

        card.AddAbility(BoastAbility.Build(card, BoastCost, new IEffect[] { boastEffect }));

        return card;
    }

    /// <summary>
    /// CR 111 / 111.4 — create one 1/1 WHITE Human Warrior creature token under
    /// <paramref name="controller"/>'s control. The printed token is white (not
    /// colourless), so the spec carries <see cref="ManaColor.White"/>.
    /// </summary>
    public static Creature CreateHumanWarriorToken(Player controller, ZoneService? zones = null)
    {
        ArgumentNullException.ThrowIfNull(controller);

        var spec = new TokenFactory.TokenSpec(
            Name: "Human Warrior",
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Human, CardSubtype.Warrior },
            Colors: new[] { ManaColor.White });

        return TokenFactory.CreateOnBattlefield(spec, controller, zones);
    }
}
