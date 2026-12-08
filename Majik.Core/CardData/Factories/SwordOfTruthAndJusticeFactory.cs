using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Sword of Truth and Justice (Modern Horizons, {3}).
///
/// Artifact — Equipment. Oracle text:
///   "Equipped creature gets +2/+2 and has protection from white and from
///    blue."
///   "Whenever equipped creature deals combat damage to a player, put a
///    +1/+1 counter on equipped creature and you may proliferate."
///   "Equip {2}."
///
/// Same shape as <see cref="SwordOfFireAndIceFactory"/> /
/// <see cref="SwordOfFeastAndFamineFactory"/>: AttachedBoostEffect at
/// Layer 7c for +2/+2, GrantAbilityEffect re-projecting
/// <see cref="ProtectionAbility"/>("white") / ProtectionAbility("blue")
/// onto the equipped creature at Layer 6, and a
/// <see cref="CombatDamageDealtEvent"/>-keyed
/// <see cref="TriggeredAbility"/> gated on the equipped creature dealing
/// damage to a player (CR 510 / CR 603.1).
///
/// ## Combat-damage rider
///
/// On resolution the rider:
/// <list type="number">
///   <item>Places one <see cref="CounterType.PlusOnePlusOne"/> counter on
///     the equipped creature (CR 122 / CR 121.2 — "put a +1/+1 counter on
///     equipped creature"). The counter goes on the live
///     <see cref="Permanent.AttachedTo"/> at resolution time, so if the
///     Sword has been detached between trigger and resolution the counter
///     no-ops rather than landing on a stale target (CR 608.2b).</item>
///   <item>Proliferates (CR 701.34) — "you may proliferate." The engine's
///     one primitive, <see cref="Majik.Core.Primitives.Proliferate"/>: the
///     controller chooses any number of permanents and players with
///     counters, none included, which is how "you may" is answered (no
///     implemented card triggers on proliferating).</item>
/// </list>
///
/// ## Lifecycle
///
/// The single-arg <see cref="Create(Player)"/> overload omits service
/// wiring and produces the correct card shape only — the trigger is
/// attached for shape but not registered with a
/// <see cref="TriggerManager"/>; protection markers remain on the
/// equipment card so <see cref="Majik.Core.Rules.Protection.HasProtectionFromColor"/>
/// still returns deterministic answers for factory-shape /
/// dispatch tests. With the runtime overload the static +2/+2 boost
/// (Layer 7c) is registered against <paramref name="continuousEffects"/>
/// and the protection grants (Layer 6) re-project onto the live equipped
/// creature; the combat trigger is registered against
/// <paramref name="triggers"/>.
///
/// ## Deferred
///
/// - <b>Attach-target prompt</b> for Equip — v1 picks the first
///   controller-side creature deterministically.
/// </summary>
[CardName("Sword of Truth and Justice")]
public static class SwordOfTruthAndJusticeFactory
{
    public const string CardName = "Sword of Truth and Justice";
    public const string Cost = "{3}";
    public const string EquipCost = "{2}";

    /// <summary>
    /// Constructs Sword of Truth and Justice with no live runtime wiring
    /// (shape / dispatcher path). The +2/+2 boost is not registered; the
    /// combat-damage trigger is attached for shape but not registered
    /// with a <see cref="TriggerManager"/>. Protection markers are
    /// present on the equipment card.
    /// </summary>
    public static Artifact Create(Player owner)
        => Create(owner, continuousEffects: null, triggers: null);

    /// <summary>
    /// Constructs Sword of Truth and Justice. When
    /// <paramref name="continuousEffects"/> is supplied the +2/+2 boost
    /// (Layer 7c) is registered against it and two Layer-6 grants
    /// project <see cref="ProtectionAbility"/>("white") /
    /// ProtectionAbility("blue") onto the live equipped creature. When
    /// <paramref name="triggers"/> is supplied the combat-damage trigger
    /// is registered so a <see cref="CombatDamageDealtEvent"/> from the
    /// equipped creature targeting a player automatically queues the
    /// ability.
    /// </summary>
    public static Artifact Create(
        Player owner,
        ContinuousEffectsService? continuousEffects,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Artifact(
            name: CardName,
            manaCost: Cost,
            subtypes: new[] { CardSubtype.Equipment });

        card.SetOwner(owner);
        card.SetController(owner);

        // --------------------------------------------------------------
        // Static continuous effect — "Equipped creature gets +2/+2."
        // CR 613 Layer 7c.
        // --------------------------------------------------------------
        if (continuousEffects != null)
        {
            continuousEffects.Register(
                new AttachedBoostEffect(card, power: 2, toughness: 2));
        }

        // --------------------------------------------------------------
        // Protection grants — "has protection from white and from blue"
        // (CR 702.16 / CR 613.1f). Same wiring as Sword of Fire and Ice.
        // --------------------------------------------------------------
        if (continuousEffects != null)
        {
            continuousEffects.Register(new GrantAbilityEffect(
                source: card,
                targetSelector: () => card.AttachedTo,
                abilityFactory: _ => new ProtectionAbility("white")));
            continuousEffects.Register(new GrantAbilityEffect(
                source: card,
                targetSelector: () => card.AttachedTo,
                abilityFactory: _ => new ProtectionAbility("blue")));
        }
        else
        {
            card.AddAbility(new ProtectionAbility("white"));
            card.AddAbility(new ProtectionAbility("blue"));
        }

        // --------------------------------------------------------------
        // Combat-damage-to-a-player trigger — CR 510 / CR 603.1.
        //   "Whenever equipped creature deals combat damage to a player,
        //    put a +1/+1 counter on equipped creature and you may
        //    proliferate."
        // --------------------------------------------------------------
        var combatEffect = new Effect(
            $"{CardName}: +1/+1 counter on equipped creature + may proliferate",
            async ctx =>
            {
                // CR 113.7a, 603.6a — the ability resolves even if its source has left the battlefield.

                // 1) +1/+1 counter on equipped creature (CR 121.2).
                var equipped = ctx.SourceView(card).Status.AttachedTo;
                if (equipped is { Zone: ZoneType.Battlefield })
                {
                    CountersService.Add(equipped, CounterType.PlusOnePlusOne, 1);
                }

                // 2) "You may proliferate." (CR 701.34): choosing nothing is
                //    the "may".
                await Majik.Core.Primitives.Proliferate.RunAsync(ctx, card.Controller ?? owner);
            });

        var combatTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<CombatDamageDealtEvent>((e, _) =>
            {
                if (e.TargetPlayer == null) return false;
                var equipped = card.AttachedTo;
                if (equipped == null) return false;
                return ReferenceEquals(e.Source, equipped);
            }),
            effects: new IEffect[] { combatEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(combatTrigger);
        triggers?.RegisterTriggeredAbility(combatTrigger);

        // --------------------------------------------------------------
        // Equip {2} — activated ability (CR 702.6).
        // --------------------------------------------------------------
        var equipAbility = new EquipActivatedAbility(
            source: card,
            cost: EquipCost,
            costProvider: PuresteelPaladinFactory.ZeroEquipCostProvider);

        card.AddAbility(equipAbility);

        return card;
    }
}
