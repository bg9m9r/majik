using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Blazing Rootwalla (Torment and many reprints, {R}).
///
/// Creature — Lizard 1/1. Oracle text (verified against Scryfall 2026-06-10):
///   "{R}: This creature gets +2/+0 until end of turn. Activate only once
///    each turn.
///    Madness {0}"
///
/// ## Madness is intrinsic — NOT wired here (CR 702.35)
/// Madness {0} rides the card while it is in hand, so it cannot hang off the
/// per-permanent ability wiring. It is handled centrally by
/// <see cref="Majik.Core.Keywords.MadnessCatalog"/> (name → cost, Blazing
/// Rootwalla = {0}) consulted by the discard funnel
/// <see cref="Majik.Core.Primitives.Fx.DiscardCard"/> — a discarded Blazing
/// Rootwalla is routed to exile and offered for its {0} madness cost
/// automatically. This factory therefore implements ONLY the card's
/// non-madness body.
///
/// The base shape (name, Creature, Lizard subtype, {R}, 1/1) is materialised
/// from the embedded JSON definition (<c>blazing-rootwalla.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The activated ability is layered
/// on here — the JSON <c>AbilityDefinition</c> schema expresses neither the
/// firebreathing pump nor the once-per-turn lock (same posture as
/// <see cref="HiredClawFactory"/>).
///
/// ## Implemented (v1)
/// - 1/1 Creature — Lizard at printed cost {R}, owner/controller wired.
/// - <b>{R}: This creature gets +2/+0 until end of turn (CR 602 / CR 613.1f
///   Layer 7c)</b> — a self-pump <see cref="ActivatedAbility"/> with a single
///   <see cref="ManaCostCost"/> of {R} and no target declarations. On
///   resolution it registers a <see cref="PumpUntilEndOfTurnEffect"/>(+2, 0)
///   on the card's <see cref="Creature.ActiveEffects"/>. When
///   <c>ActiveEffects</c> is null (shape-only path) the pump silently no-ops —
///   same posture as <see cref="WallOfFireFactory"/>'s {R}: +1/+0. Instant
///   speed (CR 602.5a default — no sorcery rider printed). The effect expires
///   at end of turn via <see cref="ContinuousEffectsService.ExpireEndOfTurn"/>
///   (CR 514.2).
/// - <b>"Activate only once each turn" (CR 602.5b)</b> — a flag in the
///   ability's <c>canActivateCheck</c> gate, set as the ability is activated and
///   cleared as each turn starts and when the card changes zones (CR 400.7).
///   Folded into the activation gate rather than a cost because the cost here is
///   plain mana.
///
/// ## Entry points
/// - <see cref="Create(CardBuildContext)"/> — what a game builds.
/// - <see cref="Create(Player)"/> — the same ability with no game to start a new
///   turn or to see the activation: the flag is set when the pump resolves.
/// </summary>
[CardName("Blazing Rootwalla")]
public static class BlazingRootwallaFactory
{
    public const string CardName = "Blazing Rootwalla";
    public const string Slug = "blazing-rootwalla";
    public const string PumpCost = "{R}";
    public const int PowerBoost = 2;
    public const int ToughnessBoost = 0;

    /// <summary>Blazing Rootwalla as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Build(ctx.Owner, ctx);
    }

    /// <summary>The printed shape and the pump, with no game to watch the turns.</summary>
    public static Creature Create(Player owner) => Build(owner, ctx: null);

    private static Creature Build(Player owner, CardBuildContext? ctx)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature, Lizard
        // subtype, {R}, 1/1). The JSON carries no abilities — the pump is
        // layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 602 / CR 613.1f Layer 7c — "{R}: This creature gets +2/+0 until
        // end of turn." Plain self-pump activated ability (not a mana ability —
        // produces no mana; uses the stack). On resolution a
        // PumpUntilEndOfTurnEffect(+2, 0) is registered against
        // card.ActiveEffects, and the once-per-turn lock is flipped. null
        // ActiveEffects (shape-only path) = silent no-op (same posture as
        // WallOfFireFactory).
        // CR 602.5b — "Activate only once each turn."
        var used = ctx?.FlagForThisTurn(card) ?? new TurnFlag();

        var pumpEffect = new Effect(
            $"{CardName}: +{PowerBoost}/+{ToughnessBoost} until end of turn ({{R}})",
            () =>
            {
                card.ActiveEffects?.Register(
                    new PumpUntilEndOfTurnEffect(card, PowerBoost, ToughnessBoost));
                used.Set();
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(PumpCost) },
            effects: new IEffect[] { pumpEffect },
            canActivateCheck: () => !used.IsSet));

        // The limit counts activations, not resolutions: it is spent while the
        // ability is still on the stack.
        ctx?.Services.EventBus.Subscribe<AbilityActivatedEvent>(e =>
        {
            if (e.Ability is ActivatedAbility a && a.Effects.Contains(pumpEffect)) used.Set();
        });

        return card;
    }
}
