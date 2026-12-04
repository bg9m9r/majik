using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Grim Lavamancer (Torment / many reprints, {R}).
///
/// Creature — Human Wizard 1/1. Oracle text (Scryfall, verified):
///   "{R}, {T}, Exile two cards from your graveyard: This creature deals
///    2 damage to any target."
///
/// The base shape (name, Creature, Human/Wizard subtypes, {R}, 1/1) is
/// materialised from the embedded JSON definition (<c>grim-lavamancer.json</c>)
/// via <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/> (same posture as
/// <see cref="StormscaleScionFactory"/>). The single activated ability is
/// layered on here — the JSON <c>AbilityDefinition</c> schema doesn't yet
/// express a multi-cost ({mana} + {T} + exile-from-graveyard) any-target
/// ping.
///
/// ## Implemented (v1)
///
/// - 1/1 Creature — Human Wizard at printed cost {R}; owner / controller
///   wired. Both <see cref="CardSubtype.Human"/> and
///   <see cref="CardSubtype.Wizard"/> are stamped so Human-tribal and
///   Wizard-tribal anchors (e.g. Adeliz, Naban) see it correctly.
///
/// - <b>{R}, {T}, Exile two cards from your graveyard: This creature deals
///   2 damage to any target (CR 602)</b>: <see cref="ActivatedAbility"/>
///   with:
///   <list type="number">
///     <item>a <see cref="ManaCostCost"/> for the printed {R} (CR 602.1b —
///       the mana symbol in the activation cost).</item>
///     <item><see cref="AdditionalCost.Tap"/> on the Lavamancer (CR 602.1b
///       — the {T} symbol; summoning-sickness / tapped-state legality is
///       handled by the cost layer, same as Fanatical Firebrand).</item>
///     <item><see cref="ExileGraveyardCardsCost"/> for "Exile two cards from
///       your graveyard" (CR 602.2b): the player chooses the two cards as the
///       ability is activated, and it cannot be activated with fewer than two
///       cards in the graveyard.</item>
///   </list>
///   A single any-target request is declared so the activating player's agent
///   picks a damage-receiving target at activation (CR 602.2b). The resolution
///   effect reads <see cref="ActivatedAbility.ChosenTargets"/> and routes the 2
///   damage through <see cref="Fx.DealDamageAny"/> so Planeswalker targets
///   convert to loyalty removal (CR 306.7).
/// </summary>
[CardName("Grim Lavamancer")]
public static class GrimLavamancerFactory
{
    public const string CardName = "Grim Lavamancer";
    public const string Slug = "grim-lavamancer";
    public const string PrintedManaCost = "{R}";
    public const int Power = 1;
    public const int Toughness = 1;
    public const int PingDamage = 2;

    /// <summary>CR 602 — printed activation mana cost: {R}.</summary>
    public const string ActivationManaCost = "{R}";

    /// <summary>Number of graveyard cards the activation cost exiles.</summary>
    public const int GraveyardExileCount = 2;

    /// <summary>
    /// Construct Grim Lavamancer owned and controlled by
    /// <paramref name="owner"/>. The {R}, {T}, Exile-two-ping activated
    /// ability is attached to the card. The ability is fully self-contained —
    /// no service wiring required.
    /// </summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Human/Wizard subtypes, {R}, 1/1). The JSON carries no abilities —
        // the ping ability is layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // ----------------------------------------------------------------
        // {R}, {T}, Exile two cards from your graveyard:
        //   This creature deals 2 damage to any target.
        // CR 602.2b — every part is a cost paid at activation, the exile
        // included (the player chooses the two cards).
        // ----------------------------------------------------------------
        // RE-SOURCE-SAFE (Agatha's Soul Cauldron, CR 613.1f / 707.2): the
        // effect reads the target off the live ResolutionContext (the chosen
        // targets of the ability that is resolving: the bearer's copy after a
        // RebindTo), not off a captured ability, and names the live source as
        // the damage source rather than the exiled card.
        var pingEffect = new Effect(
            $"{CardName}: 2 damage to any target",
            ctx =>
            {
                if (ctx.ChosenTargets.Count > 0 && ctx.ChosenTargets[0].Count > 0)
                {
                    Fx.DealDamageAny(ctx.ChosenTargets[0][0], PingDamage, (ctx.Source as Creature) ?? card);
                }
                return ValueTask.CompletedTask;
            });

        var pingAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost(ActivationManaCost),
                AdditionalCost.Tap(card),
                new ExileGraveyardCardsCost(GraveyardExileCount, "two cards"),
            },
            effects: new IEffect[] { pingEffect },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "any target",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    // CR 115.4 — "any target": a creature, planeswalker or battle
                    // on the battlefield, or a player. Without a gatherer the
                    // request had no candidates and the activation was dropped.
                    CandidateGatherer: ctx => ctx.AllPlayers
                        .SelectMany(p => p.Zones.Battlefield.GetCards())
                        .Where(Majik.Core.Targeting.DamageTargeting.IsAnyDamageTarget)
                        .Cast<object>()
                        .Concat(ctx.AllPlayers.Cast<object>())
                        .ToList()),
            },
            rebindSafe: true);

        card.AddAbility(pingAbility);

        return card;
    }
}
