using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Delighted Halfling (The Lord of the Rings:
/// Tales of Middle-earth, {G}).
///
/// Creature — Halfling Citizen 1/2.
/// Oracle text:
///   "{T}: Add {C}.
///    {T}: Add one mana of any color. Spend this mana only to cast a
///    legendary spell, and that spell can't be countered."
///
/// ## Implemented (v1)
/// - Creature body / identity / owner / controller loaded from
///   <c>Majik.Core/CardData/Cards/delighted-halfling.json</c> via
///   <see cref="CardDefinitionFactory"/>.
/// - <b>{T}: Add {C}</b> — vanilla <see cref="ManaAbility"/> carried in the
///   JSON definition. {C} folds into the generic bucket per
///   <see cref="ManaCost.Parse"/> (see ManaCost.cs:170). Unrestricted, per
///   the printed oracle (only the second ability carries the rider).
/// - <b>{T}: Add one mana of any color</b> — five <see cref="ManaAbility"/>
///   instances (one per WUBRG), the same shape Cavern of Souls / Birds of
///   Paradise / Ornithopter of Paradise use; the mana picker satisfies any
///   single colour pip via this creature.
///
/// ## Spend-restriction (v1 data, payment-gate deferred)
/// - <b>"Spend this mana only to cast a legendary spell"</b>: the five "any
///   colour" <see cref="ManaAbility"/> instances stamp a
///   <see cref="Majik.Core.Mana.SpendRestriction"/> with the predicate
///   <c>spell => spell.Card.HasSupertype(CardSupertype.Legendary)</c>
///   (CR 205.4a / 106.4). The {T}: Add {C} ability stays unrestricted.
///
///   Read from the printed sentence by <see cref="Majik.Core.Mana.PrintedSpendRestriction"/>
///   and enforced by the payment resolver (per-slot mana provenance).
/// - <b>"That spell can't be countered"</b> (CR 701.5b, #4299): the same
///   reader yields a <see cref="ManaAbility.ProvenanceReaction"/> that stamps
///   the spell this mana pays for as it is cast (same seam as Cavern of
///   Souls and Boseiju).
/// </summary>
[CardName("Delighted Halfling")]
public static class DelightedHalflingFactory
{
    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("delighted-halfling");

    // CR 106.4 / 701.5b — the printed sentence, read by the same reader every
    // restricted mana source uses (PrintedSpendRestriction): the spend
    // restriction and the "that spell can't be countered" rider come from the
    // text, so the factory cannot drop one.
    private const string RestrictedLine =
        "{T}: Add one mana of any color. Spend this mana only to cast a legendary spell, and that spell can't be countered.";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        var printed = Majik.Core.Mana.PrintedSpendRestriction.Parse(RestrictedLine, card)
            ?? throw new InvalidOperationException("Delighted Halfling's printed spend restriction is not readable");

        // {T}: Add one mana of any color. Spend this mana only to cast a
        // legendary spell, and that spell can't be countered.
        //   Modelled as five ManaAbility instances (one per WUBRG) — same
        //   pattern as Cavern of Souls and Ornithopter of Paradise. Each
        //   stamps the LegendaryOnly SpendRestriction so the generated mana
        //   will (once the payment resolver grows tag-awareness) only pay a
        //   pip on a legendary spell. The uncounterable rider is deferred
        //   (see class xmldoc). The {T}: Add {C} ability is carried in the
        //   JSON definition and stays unrestricted.
        foreach (var color in new[] { "W", "U", "B", "R", "G" })
        {
            card.AddAbility(new ManaAbility(
                card, owner, ManaCost.Parse(color),
                canActivateCheck: null,
                spendRestriction: printed.Restriction)
            {
                // CR 701.5b: the legendary spell this mana pays for can't be countered.
                ProvenanceReaction = printed.Reaction,
            });
        }

        return card;
    }
}
