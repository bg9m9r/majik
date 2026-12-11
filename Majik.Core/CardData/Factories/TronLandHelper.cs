using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Shared helper for the Urza "Tron" land cycle (Urza's Mine, Urza's
/// Tower, Urza's Power-Plant — Antiquities). Their mana abilities
/// (current Oracle text; #4126 found the old "{2}" wording here):
///
///   Urza's Mine:        "{T}: Add {C}. If you control an Urza's Power-Plant
///                        and an Urza's Tower, add {C}{C} instead."
///   Urza's Power Plant: "{T}: Add {C}. If you control an Urza's Mine and an
///                        Urza's Tower, add {C}{C} instead."
///   Urza's Tower:       "{T}: Add {C}. If you control an Urza's Mine and an
///                        Urza's Power-Plant, add {C}{C}{C} instead."
///
/// CR 605 — this is a mana ability (no stack, no targets). The "if you
/// control all three" check runs at activation time against the
/// controller's battlefield zone. The amount added is dynamic, so it's
/// wired via the <see cref="Majik.Core.Abilities.ManaAbility"/>
/// <c>Func&lt;ManaCost&gt;</c> overload — at activation we compute the
/// amount from the live battlefield state rather than baking a fixed
/// value into the ability.
///
/// "Urza's land" in the conditional is shorthand for the printed
/// subtype combination — an Urza's land has subtype <see cref="CardSubtype.Urzas"/>
/// plus exactly one of {Mine, Tower, PowerPlant}. The check tests for
/// the three secondary subtypes on permanents the controller controls.
/// </summary>
public static class TronLandHelper
{
    /// <summary>
    /// What the Tron land with subtype <paramref name="self"/> adds when
    /// tapped (current Oracle text, CR 605.1a): {C}; with the other two
    /// Urza's lands under its controller's control, Urza's Mine and Urza's
    /// Power-Plant add {C}{C} instead and Urza's Tower adds {C}{C}{C}
    /// instead. Colourless mana, not generic (CR 106.1b). Controller-only:
    /// an opponent's Tron pieces never count.
    /// </summary>
    public static ManaCost ComputeManaAddition(Player controller, CardSubtype self)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return ComputeManaAddition(controller.Zones.Battlefield.GetCards(), self);
    }

    internal static ManaCost ComputeManaAddition(IEnumerable<ICard> battlefield, CardSubtype self)
    {
        var others = new[] { CardSubtype.Mine, CardSubtype.Tower, CardSubtype.PowerPlant }.Where(st => st != self).ToArray();
        var assembled = others.All(st => battlefield.Any(c => c.HasSubtype(st)));
        if (!assembled) return ManaCost.Parse("C");
        return self == CardSubtype.Tower ? ManaCost.Parse("CCC") : ManaCost.Parse("CC");
    }
}
