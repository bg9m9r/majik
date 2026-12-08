using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Questing Beast (Throne of Eldraine, {2}{G}{G}).
///
/// Legendary Creature — Beast 4/4. Oracle text (verified against Scryfall):
///   "Vigilance, deathtouch, haste
///    Questing Beast can't be blocked by creatures with power 2 or less.
///    Combat damage that would be dealt by creatures you control can't be
///    prevented.
///    Whenever Questing Beast deals combat damage to an opponent, it deals
///    that much damage to target planeswalker that player controls."
///
/// The base shape (name, Legendary, Beast, {2}{G}{G}, 4/4) is materialised
/// from the embedded JSON definition (<c>questing-beast.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The printed behaviours are
/// layered on top here — the JSON <c>AbilityDefinition</c> schema doesn't
/// yet express keyword markers, block restrictions, or combat-damage
/// triggers, so they live in the factory (same posture as
/// <see cref="StormscaleScionFactory"/> and the other JSON-backed cards
/// whose behaviour outgrows the schema).
///
/// ## Implemented (v1)
/// - <b>Vigilance (CR 702.20)</b>, <b>Deathtouch (CR 702.2)</b>,
///   <b>Haste (CR 702.10)</b> — <see cref="KeywordAbility"/> markers read
///   directly by <see cref="Majik.Core.Combat.CombatAbilities"/> (same
///   wiring as <see cref="AkromaAngelOfWrathFactory"/>). Haste overrides
///   summoning sickness (CR 302.6) so Questing Beast can attack the turn it
///   enters.
/// - <b>Can't be blocked by creatures with power 2 or less (CR 509.1b)</b>:
///   registered as a <see cref="CantBeBlockedExceptByEffect"/> on the
///   supplied <see cref="ContinuousEffectsService"/>. The effect's contract
///   is an <i>allowed-blocker</i> predicate (a blocker is legal iff the
///   predicate returns true), so the printed "can't be blocked by power ≤ 2"
///   is expressed as its inverse: allow only blockers with power ≥ 3.
///   Power is read live so pump/shrink effects flip block legality
///   correctly. Same predicate-threshold shape the effect's own doc cites
///   (Slith Firewalker / Skulking Knight) and the same registration wiring
///   as <see cref="SignalPestFactory"/>.
/// - <b>Combat-damage-to-an-opponent → damage a planeswalker that player
///   controls (CR 510 / 603.1)</b>: a <see cref="TriggeredAbility"/> over
///   <see cref="CombatDamageDealtEvent"/> gated to this card and a non-null
///   <see cref="DamageDealtEvent.TargetPlayer"/> other than its controller.
///   The damage and the damaged player are the firing's own TriggeringAmount
///   and TriggeringPlayer; the controller chooses the planeswalker among that
///   player's as the ability is put on the stack (CR 603.3d), and with none
///   the ability is removed. The damage removes loyalty (CR 120.3c).
///
/// ## Deferred (v1 gaps)
/// - <b>"Combat damage that would be dealt by creatures you control can't
///   be prevented" (CR 615.x prevention-suppression)</b>: NO-OP. The engine
///   has prevention <i>shields</i> (<see cref="PreventAllCombatDamageShield"/>
///   et al.) but no prevention-<i>suppression</i> surface to disable them —
///   the same documented gap deferred by <see cref="WildSlashFactory"/> and
///   <see cref="SkullcrackFactory"/> ("damage can't be prevented this turn").
///   Building that infrastructure here would be half-built engine work, so
///   the clause is intentionally not wired. The keyword/block/redirect
///   clauses are fully functional; this static is the lone deferral and
///   only matters opposite a prevention effect (rare in Modern).
/// - <b>Single-target chooser</b>: see Target selection above.
///
/// CR rule references: 205.2 (Legendary), 205.3m (Beast subtype), 509.1b
/// (block restrictions), 510 (combat damage), 603.1/603.3c (triggered
/// ability + targeting), 702.2 (Deathtouch), 702.10 (Haste), 702.20
/// (Vigilance), 120.3/306.8 (damage to a planeswalker = loyalty loss).
/// </summary>
[CardName("Questing Beast")]
public static class QuestingBeastFactory
{
    public const string CardName = "Questing Beast";
    public const string Slug = "questing-beast";
    public const int Power = 4;
    public const int Toughness = 4;

    /// <summary>
    /// Minimum blocker power that may legally block Questing Beast. The
    /// printed "can't be blocked by creatures with power 2 or less" allows
    /// blockers with power 3+ (CR 509.1b).
    /// </summary>
    public const int MinBlockerPower = 3;

    /// <summary>
    /// Construct Questing Beast with no live wiring. Keyword markers and the
    /// combat-damage trigger are attached for shape; the block restriction is
    /// NOT registered (no effects service) and the trigger is not registered
    /// on a <see cref="TriggerManager"/>. This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, effects: null, triggers: null);

    /// <summary>
    /// Construct Questing Beast with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="effects">Layers service the "can't be blocked by power
    /// ≤ 2" restriction registers against (also bound onto
    /// <see cref="Creature.ActiveEffects"/> so the combat validator picks it
    /// up). Pass null to skip the block restriction.</param>
    /// <param name="triggers">When supplied, the combat-damage trigger is
    /// registered so a <see cref="CombatDamageDealtEvent"/> automatically
    /// queues the ability.</param>
    public static Creature Create(
        Player owner,
        ContinuousEffectsService? effects,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (Legendary Creature —
        // Beast, {2}{G}{G}, 4/4). The JSON carries no abilities — keywords,
        // block restriction, and the combat trigger are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // ----------------------------------------------------------------
        // Evergreen keywords — CR 702.20 Vigilance, CR 702.2 Deathtouch,
        // CR 702.10 Haste. KeywordAbility markers read directly by the
        // combat helpers (CombatAbilities.HasVigilance / HasDeathtouch /
        // HasHaste).
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Vigilance", card, owner));
        card.AddAbility(new KeywordAbility("Deathtouch", card, owner));
        card.AddAbility(new KeywordAbility("Haste", card, owner));

        // ----------------------------------------------------------------
        // CR 509.1b — "Questing Beast can't be blocked by creatures with
        // power 2 or less." Modeled as the inverse allowed-blocker predicate
        // on CantBeBlockedExceptByEffect: a blocker is legal iff its power is
        // >= 3 (MinBlockerPower). Power is read live so pump/shrink flips
        // legality. Only wired when a layers service is supplied.
        // ----------------------------------------------------------------
        if (effects != null)
        {
            card.ActiveEffects = effects;
            effects.Register(new CantBeBlockedExceptByEffect(
                source: card,
                predicate: blocker => blocker is Creature c && c.Power >= MinBlockerPower));
        }

        // ----------------------------------------------------------------
        // CR 510 / 603.1 — "Whenever Questing Beast deals combat damage to
        // an opponent, it deals that much damage to target planeswalker that
        // player controls." Capture-closure pattern (mirrors Ragavan): the
        // condition stashes the dealt amount + damaged player off the event;
        // the resolved effect redirects that much damage to a planeswalker
        // the damaged player controls.
        // ----------------------------------------------------------------
        card.AddAbility(BuildPlaneswalkerRedirect(card, owner, triggers));

        return card;
    }

    /// <summary>
    /// Build the combat-damage-to-an-opponent → planeswalker redirect
    /// trigger (CR 603.2, 603.3d).
    /// </summary>
    private static TriggeredAbility BuildPlaneswalkerRedirect(
        Creature card,
        Player controller,
        TriggerManager? triggers)
    {
        var effect = new Effect(
            "Questing Beast: deal that much damage to target planeswalker that player controls",
            static ctx =>
            {
                // CR 608.2h — "that much", and the target chosen as the trigger
                // was put on the stack.
                if (ctx.TriggeringAmount is > 0 and var amount
                    && ctx.ChosenTargets.Count > 0 && ctx.ChosenTargets[0].Count > 0
                    && ctx.ChosenTargets[0][0] is Permanent planeswalker)
                {
                    // CR 120.3c — damage to a planeswalker removes loyalty.
                    Fx.DealDamageAny(planeswalker, amount, source: ctx.Source);
                }

                return ValueTask.CompletedTask;
            });

        var trigger = new TriggeredAbility(
            source: card,
            controller: controller,
            condition: new EventTriggerCondition<CombatDamageDealtEvent>(static (e, ability) =>
            {
                // "deals combat damage to an opponent": a player other than
                // Questing Beast's controller. Creature and planeswalker damage
                // doesn't fire it.
                if (ability is not TriggeredAbility fired || !ReferenceEquals(e.Source, fired.Source)) return false;
                if (e.TargetPlayer is not { } damaged || ReferenceEquals(damaged, fired.Controller)) return false;
                fired.SetTriggeringPlayer(damaged);
                fired.SetTriggeringAmount(e.Amount);
                return true;
            }),
            effects: new IEffect[] { effect },
            activeZones: new[] { ZoneType.Battlefield },
            // CR 603.3d — "target planeswalker that player controls", chosen by
            // the controller as the trigger is put on the stack; with none the
            // ability is removed. Each firing reads its own "that player".
            targetRequestsFor: static firing => new[]
            {
                // #4602 — a legacy gatherer: "that player" is this firing's,
                // which a spec's static filter cannot read yet.
                new TargetRequest(
                    "target planeswalker that player controls", 1, 1, Array.Empty<object>(), BotIntent.Burn,
                    CandidateGatherer: _ => PlaneswalkersOf(firing.TriggeringPlayer)),
            });

        triggers?.RegisterTriggeredAbility(trigger);

        return trigger;
    }

    private static IReadOnlyList<object> PlaneswalkersOf(Player? player) =>
        player is null
            ? Array.Empty<object>()
            : player.Zones.Battlefield.GetCards()
                .OfType<Permanent>()
                .Where(p => p.IsEffectivePlaneswalker())
                .Cast<object>()
                .ToList();
}
