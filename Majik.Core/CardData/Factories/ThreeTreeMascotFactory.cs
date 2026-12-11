using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Three Tree Mascot (Bloomburrow, {2}).
///
/// Artifact Creature — Shapeshifter 2/1. Oracle text (verified against
/// Scryfall):
///   "Changeling (This card is every creature type.)
///    {1}: Add one mana of any color. Activate only once each turn."
///
/// ## Implemented (v1)
///
/// - <b>2/1 Artifact Creature — Shapeshifter</b> at {2} (colourless). The
///   base shape (name, Artifact + Creature types, Shapeshifter subtype, {2},
///   2/1) is materialised from the embedded JSON definition
///   (<c>three-tree-mascot.json</c>) via
///   <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
///   <see cref="CardDefinitionFactory.Build"/>; the Changeling subtype
///   stamping + the any-colour mana ability are layered on here. The JSON
///   <c>types</c> array carries both Artifact and Creature so
///   <see cref="Card.HasType"/> surfaces the artifact type for affinity /
///   artifact-matters consumers (CR 301.1 / 302.1).
///
/// - <b>Changeling (CR 702.73)</b> — the card is every creature type in
///   every zone. Same v1 modelling as <see cref="UnsettledMarinerFactory"/> /
///   <see cref="MutableExplorerFactory"/>: the printed
///   <see cref="Card.Subtypes"/> set is stamped with the engine's
///   currently-enumerated creature subtypes (sourced from
///   <see cref="MutavaultAnimateEffect.EveryCreatureType"/> so the changeling
///   list stays in lockstep with Mutavault's animate list — when the enum
///   grows, both pick up the new subtype with no per-card edits) plus the
///   printed <see cref="CardSubtype.Shapeshifter"/> base type, and a
///   <see cref="KeywordAbility"/>("Changeling") marker for UI / future
///   Changeling-aware enumerations. CR 702.73a: "Each object with the
///   changeling ability is each creature type. This ability works everywhere,
///   even outside the game." — stamping the printed list models that
///   static-everywhere posture (no Layer 4 registration needed).
///
/// - <b>"{1}: Add one mana of any color. Activate only once each turn."</b>
///   (CR 605.1 — mana ability, no stack). Modelled as the combination of two
///   existing engine primitives:
///     1. The any-colour fan-out from <see cref="ShimmeringGrottoFactory"/> /
///        Mana Confluence — five sibling <see cref="ManaAbility"/> slots (one
///        per WUBRG). Bots/agents pick the colour by picking the matching
///        ability slot.
///     2. The no-tap, {1}-mana-cost, once-per-turn-locked shape from
///        <see cref="WallOfRootsFactory"/>. Three Tree Mascot's ability has NO
///        {T} component (the printed cost is the {1} alone), so each slot is
///        built on the no-tap <see cref="ManaAbility"/> overload
///        (<c>tapsAsCost: false</c>) with the {1} paid via
///        <c>additionalCostPayer</c> (the same way Shimmering Grotto pays its
///        {1} rider). The creature stays untapped.
///   <b>"Activate only once each turn"</b> (CR 602.5b) is
///   <see cref="ManaAbility.OnceEachTurnLine"/>, one line SHARED across all five
///   colour slots, so using any colour uses the turn's single activation.
///
/// ## Deferred (v1 gaps)
/// - Activation of a colour mode requires {1} to already be in the mana pool.
///   The engine doesn't auto-tap other sources to feed the {1} cost (no
///   look-ahead mana-fixer planner) — the same posture every other
///   additional-mana-cost activated mana ability takes (Shimmering Grotto,
///   filter lands, signets).
/// </summary>
[CardName("Three Tree Mascot")]
public static class ThreeTreeMascotFactory
{
    public const string CardName = "Three Tree Mascot";
    public const string Slug = "three-tree-mascot";
    private const string OnceEachTurnLine = "{1}: Add one mana of any color.";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Artifact +
        // Creature types, Shapeshifter subtype, {2}, 2/1). The Changeling
        // subtype stamping + the any-colour mana ability are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.73a — Changeling: this card is every creature type. Stamp the
        // engine's currently-modelled creature subtype set on the printed body
        // so HasSubtype(Goblin), HasSubtype(Elf), etc. all return true
        // everywhere. Sourced from MutavaultAnimateEffect.EveryCreatureType so
        // the changeling list stays in lockstep (same posture as
        // UnsettledMarinerFactory). Shapeshifter (printed) is already present
        // from the JSON; dedupe against it.
        foreach (var st in MutavaultAnimateEffect.EveryCreatureType)
        {
            if (card.HasSubtype(st)) continue; // dedupe (incl. Shapeshifter)
            card.AddSubtype(st);
        }

        // Changeling keyword marker (CR 702.73) — observational; the subtype
        // stamping above drives tribal-lord interactions.
        card.AddAbility(new KeywordAbility("Changeling", card, owner));

        // ----------------------------------------------------------------
        // "{1}: Add one mana of any color." — five ManaAbility instances
        // (one per WUBRG), same any-colour fan-out as Shimmering Grotto /
        // Mana Confluence. There is NO {T} component, so each slot is built
        // on the no-tap overload (tapsAsCost: false): the {1} is paid via
        // additionalCostPayer (CR 605.1 — the {1} cost is paid as part of
        // activation).
        // CR 602.5b — "Activate only once each turn": the printed ability is
        // one ability, so the five slots share its line.
        // ----------------------------------------------------------------
        var oneGeneric = ManaCost.Parse("1");
        foreach (var color in new[] { "W", "U", "B", "R", "G" })
        {
            var mana = ManaCost.Parse(color);
            card.AddAbility(new ManaAbility(
                source: card,
                controller: owner,
                manaGenerated: mana,
                canActivateCheck: ManaRead.Cost(static () => true),
                // The ability pays the declared {1} from the pool and refuses
                // without it (#4492).
                additionalCostPayer: ManaAbilityCosts.PayMana(oneGeneric),
                tapsAsCost: false)
            {
                OnceEachTurnLine = OnceEachTurnLine,
            });
        }

        return card;
    }
}
