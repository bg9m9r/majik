using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Scrapheap Scrounger (Kaladesh, {2}).
///
/// Artifact Creature — Construct 3/2. Oracle text (verified against
/// Scryfall):
///   "This creature can't block.
///    {1}{B}, Exile another creature card from your graveyard: Return this
///    card from your graveyard to the battlefield."
///
/// The base shape (name, Creature + Artifact types, Construct subtype, {2},
/// 3/2) is materialised from the embedded JSON definition
/// (<c>scrapheap-scrounger.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/> (same posture as
/// <see cref="GrimLavamancerFactory"/> / <see cref="StormscaleScionFactory"/>).
/// "Creature" is listed first in the JSON <c>types</c> so
/// <see cref="CardDefinitionFactory.Build"/> mints a <see cref="Creature"/>
/// and adds the Artifact type as a secondary type (same as Adaptive
/// Automaton). The two printed behaviours (can't-block static +
/// graveyard-recursion activated ability) are layered on here — the JSON
/// <c>AbilityDefinition</c> schema doesn't yet express either shape.
///
/// ## Implemented (v1)
///
/// - 3/2 Artifact Creature — Construct at printed cost {2}; owner /
///   controller wired.
///
/// - <b>"This creature can't block." (CR 509.1c)</b> — registered on the
///   supplied <see cref="ContinuousEffectsService"/> as a non-expiring
///   <c>RuleEffects.Cant</c> with
///   <see cref="CombatRestriction.CannotBlock"/> scoped to Scrapheap
///   Scrounger (identical shape to <see cref="GravecrawlerFactory"/> /
///   Bloodghast). <see cref="Majik.Core.Combat.CombatValidator"/> consults
///   the restriction directly. The single-arg <see cref="Create(Player)"/>
///   path attaches the card shape + the activated ability but does NOT
///   register the restriction (no effects service available); use the
///   two-arg overload for production wiring.
///
/// - <b>"{1}{B}, Exile another creature card from your graveyard: Return
///   this card from your graveyard to the battlefield." (CR 602)</b>: an
///   <see cref="ActivatedAbility"/> sourced on this card. The printed
///   {1}{B} mana cost (<see cref="ManaCostCost"/>) and "Exile another
///   creature card from your graveyard" (<see cref="ExileGraveyardCardsCost"/>)
///   are both costs paid at activation (CR 602.2b): the player chooses the
///   creature card, Scrounger itself never pays for itself, and the ability
///   cannot be activated without another creature card there. The ability
///   works from the graveyard (CR 113.6, <see cref="ActivatedAbility.ActivatedFrom"/>),
///   so it is offered only while Scrounger is in its owner's graveyard. The
///   effect returns it to the battlefield through the zone service, so enters
///   triggers and replacements see the move (CR 603.6a); if Scrounger has left
///   the graveyard by then it does nothing (CR 608.2b).
///
/// ## Notes
///
/// - The shape-only <see cref="Create(Player)"/> path skips the
///   <c>RuleEffects.Cant</c> registration (no effects service
///   to register against); production callers thread the live service via
///   the two-arg overload (same posture as <see cref="GravecrawlerFactory"/>).
/// </summary>
[CardName("Scrapheap Scrounger")]
public static class ScrapheapScroungerFactory
{
    public const string CardName = "Scrapheap Scrounger";
    public const string Slug = "scrapheap-scrounger";

    /// <summary>CR 602 — printed activation mana cost: {1}{B}.</summary>
    public const string ActivationManaCost = "{1}{B}";

    /// <summary>
    /// Construct Scrapheap Scrounger with no continuous-effects service. The
    /// card has the correct shape (name, types, Construct subtype, {2}, 3/2)
    /// and the graveyard-recursion activated ability is attached, but the
    /// "can't block" restriction is NOT registered (no service to register
    /// against). Suitable for shape / dispatcher tests. This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) => Create(owner, effects: null);

    /// <summary>
    /// Construct Scrapheap Scrounger with an optional
    /// <see cref="ContinuousEffectsService"/>. When the service is supplied
    /// the "can't block" rider is registered as a non-expiring
    /// <c>RuleEffects.Cant</c> bound to Scrounger so
    /// <see cref="Majik.Core.Combat.CombatValidator"/> rejects block
    /// declarations naming it (CR 509.1c). The graveyard-recursion activated
    /// ability is attached regardless of the service.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="effects">Continuous-effects service. May be null — the
    /// can't-block restriction is then skipped (shape only).</param>
    public static Creature Create(Player owner, ContinuousEffectsService? effects)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature +
        // Artifact, Construct subtype, {2}, 3/2). "Creature" is listed first
        // so Build mints a Creature; Artifact is added as a secondary type.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // ----------------------------------------------------------------
        // "This creature can't block." — CR 509.1c.
        // Permanent restriction (expiresAtEndOfTurn = false) registered on
        // the ContinuousEffectsService so CombatValidator.CanBlock returns
        // false for Scrounger. Mirrors Gravecrawler's permanent can't-block
        // restriction (same shape, same gate).
        // ----------------------------------------------------------------
        effects?.Register(RuleEffects.Cant(
            CombatRestriction.CannotBlock,
            target: card,
            untilEndOfTurn: false));

        // ----------------------------------------------------------------
        // {1}{B}, Exile another creature card from your graveyard:
        //   Return this card from your graveyard to the battlefield.
        // CR 602.2b / 113.6 — activated from the graveyard; both parts of the
        // cost are paid at activation (the player chooses the creature card).
        // ----------------------------------------------------------------
        var returnEffect = Effect.WithContext(
            $"{CardName}: return this card from your graveyard to the battlefield",
            ctx =>
            {
                // CR 608.2b — Scrounger must still be in its owner's graveyard.
                if (!ctx.SourceIsStillThatCard(abilitySource, ZoneType.Graveyard) || !owner.Zones.Graveyard.GetCards().Contains(abilitySource))
                {
                    return;
                }

                Majik.Core.Primitives.Fx.ReturnFromGraveyardToBattlefield(
                    abilitySource, owner, Majik.Core.Services.ZoneServiceRegistry.Get(owner));
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost(ActivationManaCost),
                new ExileGraveyardCardsCost(1, "another creature card", c => c.HasType(CardType.Creature), another: card),
            },
            effects: new IEffect[] { returnEffect })
        {
            ActivatedFrom = ZoneType.Graveyard,
        });

        return card;
    }
}
