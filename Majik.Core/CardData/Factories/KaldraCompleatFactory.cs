using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Kaldra Compleat — {7} Legendary Artifact — Equipment (Modern Horizons 2).
///   "Living weapon (When this Equipment enters, create a 0/0 black Phyrexian
///    Germ creature token, then attach this to it.)"
///   "Indestructible"
///   "Equipped creature gets +5/+5 and has first strike, trample,
///    indestructible, haste, and 'Whenever this creature deals combat damage
///    to a creature, exile that creature.'"
///   "Equip {7}"
///
/// <list type="bullet">
/// <item><b>Living weapon</b> (CR 702.92a, 603.6a): an enters trigger that
/// creates a 0/0 black Phyrexian Germ and attaches the Equipment to it, if the
/// Equipment is still on the battlefield. The Germ lives on the +5/+5.</item>
/// <item><b>Indestructible</b> (CR 702.12): printed on the Equipment itself.</item>
/// <item><b>Equipped creature gets +5/+5</b> (CR 613.4c, 301.5): layer 7c,
/// read from what the Equipment is attached to as it is computed.</item>
/// <item><b>Has first strike, trample, indestructible, haste and the exile
/// trigger</b> (CR 613.1f, 113.3d): layer 6 grants to the equipped creature.
/// The trigger is the creature's own ability, so it follows the creature's
/// controller (CR 113.7, 113.8) and names the creature it damaged as it
/// triggers (CR 603.3, 400.7): two blockers damaged at once each get their own
/// firing.</item>
/// <item><b>Equip {7}</b> (CR 702.6): the shared equip ability.</item>
/// </list>
///
/// <para>A game builds it through <see cref="Create(CardBuildContext)"/>: the
/// boost and the grants are made while it is on the battlefield and gone when
/// it leaves (CR 611.3a, 400.7).</para>
/// </summary>
[CardName("Kaldra Compleat")]
public static class KaldraCompleatFactory
{
    public const string CardName = "Kaldra Compleat";
    public const string Cost = "{7}";
    public const string EquipCost = "{7}";
    public const int Boost = 5;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("kaldra-compleat");

    /// <summary>Kaldra Compleat as a game builds it: the Equipment, and the
    /// static abilities it gives the equipped creature.</summary>
    public static Artifact Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);

        // "Equipped creature gets +5/+5" — CR 613.4c.
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => PtEffects.AttachedBoost(card, power: Boost, toughness: Boost));

        // "... and has first strike, trample, indestructible, haste, and
        // '[the exile trigger]'" — CR 613.1f.
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.AttachedHas(card, GrantedAbility.Keyword("First strike")));
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.AttachedHas(card, GrantedAbility.Keyword("Trample")));
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.AttachedHas(card, GrantedAbility.Keyword("Indestructible")));
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.AttachedHas(card, GrantedAbility.Keyword("Haste")));
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.AttachedHas(card, GrantedAbility.Triggered(
            "Whenever this creature deals combat damage to a creature, exile that creature.",
            static bearer => BuildExileTrigger(bearer))));
        return card;
    }

    /// <summary>The Equipment with its own abilities (living weapon,
    /// indestructible, equip), before any game gives the equipped creature
    /// anything.</summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Artifact)CardDefinitionFactory.Build(Definition, owner);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // Indestructible on the Equipment itself — CR 702.12.
        card.AddAbility(new KeywordAbility("Indestructible", card, owner));

        // Living weapon — CR 702.92a, 603.6a. The Germ enters 0/0; once the
        // +5/+5 applies it is 5/5, so it survives state-based actions
        // (CR 704.5f).
        var livingWeaponEffect = Effect.WithContext(
            $"{CardName}: living weapon — create 0/0 black Phyrexian Germ + attach",
            rc =>
            {
                // CR 113.7a, 603.6a — the ability resolves even if its source has left the battlefield.
                var you = rc.You(abilitySource);

                var spec = new TokenFactory.TokenSpec(
                    Name: "Germ",
                    Power: 0,
                    Toughness: 0,
                    Subtypes: new[] { CardSubtype.Phyrexian, CardSubtype.Germ },
                    Colors: new[] { ManaColor.Black });

                var germ = TokenFactory.CreateOnBattlefield(spec, you, ResolvingGame.Zones(rc, null));
                // CR 702.92a — the Germ is created even if the Equipment has left; it
                // is attached only if the Equipment is still on the battlefield.
                if (abilitySource.Zone == ZoneType.Battlefield) abilitySource.AttachTo(germ);
            });

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { livingWeaponEffect },
            activeZones: new[] { ZoneType.Battlefield }));

        // Equip {7} — CR 702.6.
        card.AddAbility(new EquipActivatedAbility(source: card, cost: EquipCost));

        return card;
    }

    /// <summary>
    /// "Whenever this creature deals combat damage to a creature, exile that
    /// creature" (CR 603.1, 510.2), the ability of <paramref name="bearer"/>
    /// (CR 113.7, 113.8). Each firing names the creature it damaged
    /// (CR 603.3, <see cref="TriggeredAbility.SetTriggeringObject(Card)"/>), and
    /// exiles it only if it is still that object on the battlefield
    /// (CR 400.7, 608.2b).
    /// </summary>
    private static TriggeredAbility BuildExileTrigger(Permanent bearer)
    {
        var exileEffect = new Effect(
            $"{CardName}: exile creature that took combat damage",
            async rc =>
            {
                if (rc.TriggeringObject?.Card is not Permanent victim) return;
                if (!rc.TriggeringCardIsStillThatCard(victim, ZoneType.Battlefield)) return;

                // CR 701.10 — exile the damaged creature.
                await Fx.MoveToExileAsync(victim, rc).ConfigureAwait(false);
            });

        return new TriggeredAbility(
            source: bearer,
            controller: bearer.Controller ?? bearer.Owner!,
            condition: new EventTriggerCondition<CombatDamageDealtEvent>((e, ability) =>
            {
                if (!ReferenceEquals(e.Source, bearer)) return false;
                // CR 120.3e — a creature now (a land animated into one is damaged as one).
                if (e.Target is not Permanent victim || !victim.IsEffectivelyCreature()) return false;
                (ability as TriggeredAbility)?.SetTriggeringObject(victim);
                return true;
            }),
            effects: new IEffect[] { exileEffect },
            activeZones: new[] { ZoneType.Battlefield });
    }
}
