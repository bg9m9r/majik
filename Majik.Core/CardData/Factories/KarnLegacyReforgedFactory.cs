using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Karn, Legacy Reforged (Dominaria United, {5}).
///
/// Legendary Artifact Creature — Golem. Oracle text (verified against
/// Scryfall):
///   "Karn's power and toughness are each equal to the greatest mana value
///    among artifacts you control.
///    At the beginning of your upkeep, add {C} for each artifact you
///    control. This mana can't be spent to cast nonartifact spells. Until
///    end of turn, you don't lose this mana as steps and phases end."
///
/// ## Implemented (v1)
/// - {5} Legendary Artifact Creature — Golem. Both card types stamped
///   (CR 301.1 — Artifact Creature) and the Legendary supertype seeded.
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
/// - <b>Upkeep mana trigger</b> (CR 603.1) — "At the beginning of your
///   upkeep, add {C} for each artifact you control." On resolution the
///   controller's battlefield artifacts are counted and that many colorless
///   ({C}) mana are added to the pool, carrying TWO riders:
///     1. <b>Spend-restriction</b> (CR 106.4) — "This mana can't be spent to
///        cast nonartifact spells." Modelled as a
///        <see cref="SpendRestriction"/> whose predicate admits only
///        artifact spells; the
///        <see cref="Majik.Core.Costs.ManaPaymentResolver"/> gate withholds
///        these colorless units from any payment for a nonartifact spell
///        (rejecting it atomically) and lets them pay an artifact spell.
///     2. <b>Doesn't-empty</b> (CR 500.4 exception) — "Until end of turn, you
///        don't lose this mana as steps and phases end." Each unit's
///        <see cref="ManaProvenanceSlot.DoesNotEmpty"/> flag keeps it
///        floating across step/phase-boundary empties; it lapses on the
///        end-of-turn empty (CR 514.2).
///
/// ## Notes
/// </summary>
[CardName("Karn, Legacy Reforged")]
public static class KarnLegacyReforgedFactory
{
    private const string CardName = "Karn, Legacy Reforged";
    private const string Cost = "{5}";

    // CR 106.4 — "This mana can't be spent to cast nonartifact spells."
    // Shared static restriction (delegate-by-reference equality) so every
    // produced {C} unit carries the same restriction instance. Admits only
    // artifact spells; everything else (including a null/no-spell context
    // such as an ability-activation cost) is rejected — SatisfiedBy treats a
    // null spell as "no permission".
    private static readonly SpendRestriction ArtifactSpellsOnly =
        new("artifact spell", spell => spell.Card.HasType(CardType.Artifact));

    /// <summary>
    /// Greatest mana value among the artifacts <paramref name="controller"/>
    /// controls on the battlefield (CR 202.3 — mana value of the printed
    /// mana cost). Returns 0 when the controller controls no artifacts. Pure
    /// helper exposed for tests; mirrors the closure baked into the live CDA.
    /// </summary>
    public static int GreatestArtifactManaValue(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return GreatestManaValue(controller.Zones.Battlefield.GetCards().Where(c => c.HasType(CardType.Artifact)));
    }

    /// <summary>CR 202.3 — the greatest mana value among the given permanents; 0 with none.</summary>
    private static int GreatestManaValue(IEnumerable<ICard> cards) =>
        cards.Select(c => string.IsNullOrWhiteSpace(c.ManaCost) ? 0 : ManaCost.Parse(c.ManaCost).TotalValue)
            .DefaultIfEmpty(0)
            .Max();

    /// <summary>
    /// Count of artifacts <paramref name="controller"/> controls on the
    /// battlefield (CR 109.2). Pure helper exposed for tests; mirrors the
    /// closure the upkeep trigger reads at resolution.
    /// </summary>
    public static int ArtifactsControlled(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        var count = 0;
        foreach (var card in controller.Zones.Battlefield.GetCards())
        {
            if (card.HasType(CardType.Artifact)) count++;
        }
        return count;
    }

    /// <summary>Build the card, with its characteristic-defining ability. The
    /// triggered abilities register with the supplied services when given.</summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T is CDA-defined ("*/*"); seed 0/0 placeholders since
        // Layer 7a overwrites them on every Compute.
        var card = new Creature(
            name: CardName,
            manaCost: Cost,
            power: 0,
            toughness: 0,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Golem });

        // CR 301.1 — Artifact Creature: additively flag the Artifact type so
        // HasType lookups (and Karn's own artifact-counting clauses) see both
        // types.
        card.AddCardType(CardType.Artifact);

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Upkeep mana trigger — CR 603.1.
        //   "At the beginning of your upkeep, add {C} for each artifact you
        //    control. This mana can't be spent to cast nonartifact spells.
        //    Until end of turn, you don't lose this mana as steps and phases
        //    end."
        // ----------------------------------------------------------------
        var upkeepEffect = Effect.WithContext(
            $"{CardName}: add {{C}} per artifact (artifact-spells-only, doesn't empty)",
            rc =>
            {
                // "You" is the resolving ability's controller (CR 603.3a, #4225).
                var you = rc.You(card);
                var artifacts = ArtifactsControlled(you);
                if (artifacts <= 0) return;

                // {C} × artifacts — colorless mana (CR 107.4c, a tagged subset
                // of the Generic bucket per CR 106.1b), each unit carrying the
                // artifact-spell spend-restriction (CR 106.4) AND the doesn't-
                // empty rider (CR 500.4 exception). Built as N "C" pips so the
                // produced mana is the colorless TYPE, not plain generic.
                var mana = ManaCost.Parse(new string('C', artifacts));
                you.AddManaToPool(
                    mana,
                    provenanceSource: card,
                    restriction: ArtifactSpellsOnly,
                    lasts: Majik.Core.Mana.ManaDuration.Turn);
            });

        var trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(owner, Majik.Core.StateMachine.StepStateType.Upkeep),
            effects: new IEffect[] { upkeepEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(
            ctx => GreatestManaValue(ctx.PermanentsYouControl(CardType.Artifact))));

        return card;
    }

}
