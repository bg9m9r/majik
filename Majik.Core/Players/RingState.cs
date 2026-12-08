using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Players;

/// <summary>
/// CR 701.54 — "The Ring tempts you" subsystem. Models the per-player
/// emblem named <b>The Ring</b> together with the tempt counter and the
/// Ring-bearer designation. Reusable infrastructure shared by every
/// Lord-of-the-Rings card that tempts (Boromir, Frodo, Call of the Ring,
/// the One Ring promo, etc.) — a card tempts its controller via
/// <see cref="Player.TheRingTemptsYou(Cards.Permanent)"/>, which delegates
/// here.
///
/// ## What the Ring tracks (CR 701.54)
/// - <b>Tempt count</b> (<see cref="TemptCount"/>) — how many times this
///   player has been tempted. Drives which staged abilities are live.
/// - <b>Ring-bearer designation</b> (<see cref="RingBearer"/>, CR 701.54b/e)
///   — a non-copiable designation on one permanent the player controls.
///   "is your Ring-bearer" is true iff that permanent is on the
///   battlefield under this player's control with the designation
///   (<see cref="IsRingBearer(Cards.Permanent)"/>).
///
/// ## Staged abilities (CR 701.54c)
/// The emblem always has the always-on block restriction; the three
/// triggered abilities turn on as the tempt count crosses 2 / 3 / 4. Each
/// triggered ability is registered with the <see cref="TriggerManager"/>
/// once at Ring creation and guards on <see cref="TemptCount"/> at fire
/// time (CR 701.54c thresholds are "tempted 2/3/4 or more times"), so the
/// abilities self-activate as the player is tempted again without
/// re-registration.
///
/// - <b>(always)</b> "Your Ring-bearer is legendary and can't be blocked by
///   creatures with greater power." Modelled as a
///   <see cref="CantBeBlockedExceptByEffect"/> on the current Ring-bearer
///   (predicate: blocker power ≤ Ring-bearer power, CR 509.1b). The
///   effect follows the designation — it is moved when the bearer changes
///   (<see cref="DesignateRingBearer"/>). The "is legendary" half is a
///   designation property surfaced via <see cref="RingBearerIsLegendary"/>
///   (the legend rule consults Ring-bearer designation, CR 704.5j); the
///   engine does not yet layer-mutate the supertype list, matching the
///   shape-only legendary posture used elsewhere.
/// - <b>(2+)</b> "Whenever your Ring-bearer attacks, draw a card, then
///   discard a card."
/// - <b>(3+)</b> "Whenever your Ring-bearer becomes blocked by a creature,
///   the blocking creature's controller sacrifices it at end of combat."
/// - <b>(4+)</b> "Whenever your Ring-bearer deals combat damage to a player,
///   each opponent loses 3 life."
/// </summary>
public sealed class RingState
{
    private readonly Player _owner;
    private readonly IEventBus? _eventBus;
    private readonly TriggerManager? _triggers;
    private readonly Func<IReadOnlyList<Player>>? _allPlayersResolver;

    private Permanent? _ringBearer;
    private CantBeBlockedExceptByEffect? _bearerBlockRestriction;
    private GrantSupertypeEffect? _bearerLegendaryGrant;

    /// <summary>Pending end-of-combat sacrifices queued by the 3+ ability —
    /// blockers of the Ring-bearer whose controllers must sacrifice them at
    /// end of combat (CR 701.54c). Keyed by combat instance so a fresh
    /// combat doesn't inherit a prior combat's queue.</summary>
    private readonly List<(Player Controller, Permanent Blocker)> _pendingEndOfCombatSacrifices = new();

    /// <summary>
    /// CR 701.54 — the Ring's owner is the tempted player; the emblem named
    /// The Ring lives in their command zone. The optional services let the
    /// staged triggered abilities drive themselves off the live event bus;
    /// when null the Ring is structural only (tempt counting + designation
    /// still work, abilities don't auto-fire).
    /// </summary>
    public RingState(
        Player owner,
        IEventBus? eventBus = null,
        TriggerManager? triggers = null,
        Func<IReadOnlyList<Player>>? allPlayersResolver = null)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _eventBus = eventBus;
        _triggers = triggers;
        _allPlayersResolver = allPlayersResolver;

        RegisterStagedTriggers();
    }

    /// <summary>CR 701.54 — how many times this player has been tempted.</summary>
    public int TemptCount { get; private set; }

    /// <summary>CR 701.54b — the permanent currently carrying the Ring-bearer
    /// designation, or null if the player has no Ring-bearer. Not a copiable
    /// value.</summary>
    public Permanent? RingBearer => _ringBearer;

    /// <summary>CR 701.54c — the always-on emblem clause makes the Ring-bearer
    /// legendary. True iff a Ring-bearer is designated. The actual supertype
    /// is now layer-mutated: <see cref="DesignateRingBearer"/> registers a
    /// <see cref="GrantSupertypeEffect"/> (Layer 4) granting
    /// <see cref="CardSupertype.Legendary"/> to the bearer, so the legend-rule
    /// SBA observes it via the effective supertype set (CR 704.5k). This
    /// property remains as the convenience designation read.</summary>
    public bool RingBearerIsLegendary => _ringBearer != null;

    /// <summary>CR 701.54e — true iff <paramref name="permanent"/> is on the
    /// battlefield under this player's control AND currently carries the
    /// Ring-bearer designation.</summary>
    public bool IsRingBearer(Permanent permanent)
    {
        if (permanent == null) return false;
        if (!ReferenceEquals(_ringBearer, permanent)) return false;
        return permanent.Zone == ZoneType.Battlefield
               && ReferenceEquals(permanent.Controller, _owner);
    }

    /// <summary>
    /// CR 701.54a/d — perform one "the Ring tempts you" instruction.
    /// Increments the tempt count and (if a creature is offered) re-designates
    /// the Ring-bearer. Per CR 701.54a the player chooses a creature they
    /// control to become the Ring-bearer; <paramref name="chosenBearer"/> is
    /// that choice. Passing null leaves the existing Ring-bearer in place
    /// (legal when the player controls no creature — the tempt still counts,
    /// CR 701.54d).
    /// </summary>
    public void Tempt(Permanent? chosenBearer)
    {
        TemptCount++;
        if (chosenBearer != null)
        {
            DesignateRingBearer(chosenBearer);
        }
    }

    /// <summary>
    /// CR 701.54a/b — move the Ring-bearer designation onto
    /// <paramref name="bearer"/>. The designation is unique: assigning it to a
    /// new creature removes it from the previous one. The always-on
    /// block restriction (CR 509.1b) follows the designation.
    /// </summary>
    public void DesignateRingBearer(Permanent bearer)
    {
        ArgumentNullException.ThrowIfNull(bearer);

        // Move the "can't be blocked by greater power" restriction off the
        // old bearer and onto the new one.
        if (_ringBearer is { } oldBearer && _bearerBlockRestriction != null)
        {
            oldBearer.ActiveEffects?.Unregister(_bearerBlockRestriction);
        }
        _bearerBlockRestriction = null;

        // CR 701.54c / CR 205.4 — move the "is legendary" supertype grant off
        // the old bearer (revoking the granted Legendary) before re-anchoring
        // it on the new one. The legend rule reads effective supertypes, so an
        // ex-bearer immediately stops counting as legendary.
        if (_ringBearer != null && _bearerLegendaryGrant != null)
        {
            _ringBearer.ActiveEffects?.Unregister(_bearerLegendaryGrant);
        }
        _bearerLegendaryGrant = null;

        _ringBearer = bearer;

        // CR 701.54c — "Your Ring-bearer is legendary." Layer-4 supertype
        // grant on the new bearer (any permanent type). Routed through
        // GrantSupertypeEffect so LegendRuleCheck's effective-supertype read
        // sees it (closes the v1 designation-property gap).
        // Mint the bearer's layers service BUS-WIRED when a bus is available so
        // its generation cache invalidates on external events (CR 613
        // memoization). The Ring-bearer can be ANY permanent the controller
        // designates, including a CDA (Tarmogoyf, Death's Shadow, …) whose P/T
        // reads external state via this same ActiveEffects instance; a busless
        // one would serve a stale cached P/T after, e.g., a graveyard or
        // life-total change. Busless only when no bus was supplied (standalone
        // construction).
        // Mint the bearer's layers service BUS-WIRED when a bus is available so
        // its generation cache invalidates on external events (CR 613
        // memoization). The Ring-bearer can be ANY permanent the controller
        // designates, including a CDA (Tarmogoyf, Death's Shadow, …) whose P/T
        // reads external state via this same ActiveEffects instance; a busless
        // one would serve a stale cached P/T after, e.g., a graveyard or
        // life-total change. Busless only when no bus was supplied (standalone
        // construction).
        bearer.ActiveEffects ??= _eventBus != null
            ? new ContinuousEffectsService(_eventBus)
            : new ContinuousEffectsService();
        _bearerLegendaryGrant = GrantSupertypeEffect.ForPermanent(
            bearer, CardSupertype.Legendary);
        bearer.ActiveEffects.Register(_bearerLegendaryGrant);

        // CR 701.54c — "can't be blocked by creatures with greater power".
        // A would-be blocker is legal iff its power ≤ the Ring-bearer's, both
        // as they are now (CR 613.4): the bearer is whatever creature was
        // chosen, a land animated into one included.
        _bearerBlockRestriction = new CantBeBlockedExceptByEffect(
            bearer,
            blocker => blocker is Permanent c && c.GetEffectivePower() <= bearer.GetEffectivePower());
        bearer.ActiveEffects.Register(_bearerBlockRestriction);
    }

    // ------------------------------------------------------------------
    // Staged triggered abilities (CR 701.54c). Registered once; each guards
    // on the live TemptCount threshold at fire time.
    // ------------------------------------------------------------------

    private void RegisterStagedTriggers()
    {
        if (_triggers == null) return;

        RegisterAttackDrawDiscardTrigger();
        RegisterBlockedSacrificeTrigger();
        RegisterCombatDamageLifeLossTrigger();
    }

    /// <summary>CR 701.54c (2+) — "Whenever your Ring-bearer attacks, draw a
    /// card, then discard a card." (CR 508.1f). Guards on the live
    /// <see cref="TemptCount"/> threshold at fire time.</summary>
    private void RegisterAttackDrawDiscardTrigger()
    {
        Permanent? attackingBearer = null;
        var attackTrigger = new TriggeredAbility(
            source: _owner,
            controller: _owner,
            condition: new EventTriggerCondition<CreatureAttacksEvent>((e, _) =>
            {
                if (TemptCount < 2) return false;
                if (!IsRingBearer(e.Attacker)) return false;
                attackingBearer = e.Attacker;
                return true;
            }),
            effects: new IEffect[]
            {
                new Effect("The Ring (2+): draw a card, then discard a card", () =>
                {
                    attackingBearer = null;
                    var drawn = Majik.Core.Primitives.Fx.DrawCards(_owner, 1);
                    if (drawn.Count == 0) return;
                    Majik.Core.Primitives.Fx.Discard(_owner, 1);
                }),
            },
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Command });
        _triggers!.RegisterTriggeredAbility(attackTrigger);
    }

    /// <summary>CR 701.54c (3+) / CR 509.1g — "Whenever your Ring-bearer
    /// becomes blocked by a creature, the blocking creature's controller
    /// sacrifices it at end of combat." Splits across two bus listeners:
    /// the BlockersDeclaredEvent trigger queues each blocker, and a
    /// CombatEndedEvent drain executes the sacrifices (CR 701.54c /
    /// 701.16).</summary>
    private void RegisterBlockedSacrificeTrigger()
    {
        var blockedTrigger = new TriggeredAbility(
            source: _owner,
            controller: _owner,
            condition: new EventTriggerCondition<BlockersDeclaredEvent>((e, _) =>
            {
                if (TemptCount < 3) return false;
                if (_ringBearer == null) return false;
                var attacker = e.Combat.Attackers
                    .FirstOrDefault(a => ReferenceEquals(a.Creature, _ringBearer));
                return attacker != null && attacker.Blockers.Count > 0;
            }),
            effects: new IEffect[]
            {
                new Effect("The Ring (3+): queue blocker sacrifice at end of combat", () =>
                {
                    if (_ringBearer == null) return;
                    var atk = _lastBlockedCombat?.Attackers
                        .FirstOrDefault(a => ReferenceEquals(a.Creature, _ringBearer));
                    if (atk == null) return;
                    foreach (var blocker in atk.Blockers)
                    {
                        var ctrl = blocker.Creature.Controller;
                        if (ctrl == null) continue;
                        _pendingEndOfCombatSacrifices.Add((ctrl, blocker.Creature));
                    }
                }),
            },
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Command });
        _triggers!.RegisterTriggeredAbility(blockedTrigger);

        // Capture the Combat handle so the effect closure can read blockers.
        _eventBus?.Subscribe<BlockersDeclaredEvent>(e => _lastBlockedCombat = e.Combat);

        // CR 701.54c / CR 701.16 — drain the queue at end of combat.
        _eventBus?.Subscribe<CombatEndedEvent>(_ => DrainPendingEndOfCombatSacrifices());
    }

    /// <summary>End-of-combat drain — each queued blocker's controller
    /// sacrifices it.</summary>
    private void DrainPendingEndOfCombatSacrifices()
    {
        foreach (var (controller, blocker) in _pendingEndOfCombatSacrifices.ToList())
        {
            if (blocker.Zone != ZoneType.Battlefield) continue;
            if (!ReferenceEquals(blocker.Controller, controller)) continue;
            var owner = blocker.Owner ?? controller;
            controller.Zones.Battlefield.RemoveCard(blocker);
            owner.Zones.Graveyard.AddCard(blocker);
        }
        _pendingEndOfCombatSacrifices.Clear();
        _lastBlockedCombat = null;
    }

    /// <summary>CR 701.54c (4+) / CR 510 — "Whenever your Ring-bearer deals
    /// combat damage to a player, each opponent loses 3 life."</summary>
    private void RegisterCombatDamageLifeLossTrigger()
    {
        var combatDamageTrigger = new TriggeredAbility(
            source: _owner,
            controller: _owner,
            condition: new EventTriggerCondition<CombatDamageDealtEvent>((e, _) =>
            {
                if (TemptCount < 4) return false;
                if (_ringBearer == null) return false;
                if (!ReferenceEquals(e.Source, _ringBearer)) return false;
                return e.TargetPlayer != null;
            }),
            effects: new IEffect[]
            {
                new Effect("The Ring (4+): each opponent loses 3 life", () =>
                {
                    var everyone = _allPlayersResolver?.Invoke()
                        ?? (IReadOnlyList<Player>)new[] { _owner };
                    foreach (var p in everyone)
                    {
                        if (ReferenceEquals(p, _owner)) continue;
                        if (p.HasLost) continue;
                        Fx.LoseLife(p, 3);
                    }
                }),
            },
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Command });
        _triggers!.RegisterTriggeredAbility(combatDamageTrigger);
    }

    private Majik.Core.Combat.Combat? _lastBlockedCombat;
}
