using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Phantasmal Image — {1}{U}, Creature — Illusion 0/0. "You may have this
/// creature enter as a copy of any creature on the battlefield, except it's an
/// Illusion in addition to its other types and it has "When this creature
/// becomes the target of a spell or ability, sacrifice it.""
///
/// <para>The copy and the Illusion are read from the card's text by
/// <see cref="EntersAsCopyBinder"/>. The quoted ability is not read from text:
/// the factory gives it to the card, which keeps it as a copy.</para>
/// </summary>
[CardName("Phantasmal Image")]
public static class PhantasmalImageFactory
{
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed: Creature — Illusion {1}{U}, 0/0.
        var card = new Creature(
            name: "Phantasmal Image",
            manaCost: "{1}{U}",
            power: 0,
            toughness: 0,
            subtypes: new[] { CardSubtype.Illusion });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Targeted-by-spell-or-ability self-sacrifice trigger — CR
        // 603.6c, 115.6.
        //   "When this creature becomes the target of a spell or ability,
        //    sacrifice it."
        //
        // Fires on TargetsChosenEvent where ANY chosen target references
        // this Phantasmal Image. Unlike Bonecrusher Giant (spell-only),
        // both spells and abilities (activated/triggered) trigger this.
        // ----------------------------------------------------------------
        var condition = new EventTriggerCondition<TargetsChosenEvent>((e, _) =>
        {
            // Match on any chosen target referencing this card — Permanent
            // or Card target types (CR 115.4: spells/abilities target
            // permanents on the battlefield, so Permanent is the common
            // case; Card covers grave/exile-zone targeting for symmetry
            // with Bonecrusher's predicate).
            return e.Targets.Any(t =>
                (t.TargetType == TargetType.Permanent || t.TargetType == TargetType.Card)
                && t is Target concrete
                && ReferenceEquals(concrete.TargetObject, abilitySource));
        });

        var sacEffect = new Effect(
            "Phantasmal Image: sacrifice it",
            async ctx =>
            {
                // Only sacrifice if still on the battlefield — if it's
                // already left (e.g. a previous trigger this turn already
                // sacrificed it, or another effect moved it), the
                // sacrifice is a no-op (CR 701.16, CR 603.7c).
                if (!ctx.SourceIsStillThatPermanent(abilitySource)) return;

                // CR 701.16 — sacrifice bypasses Indestructible /
                // regeneration (CR 702.12b, CR 701.15c). Pass the
                // Sacrifice reason so the binder doesn't gate.
                await OracleSpellBinder.MoveToGraveyardAsync(abilitySource, Majik.Core.Zones.ZoneMoveReason.Sacrifice, ctx).ConfigureAwait(false);
            });

        var trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { sacEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(trigger);

        return card;
    }
}
