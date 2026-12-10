using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Animate Dead enchants a graveyard card as it enters. Its triggered ability
/// returns that card and changes which object it can enchant (Rule 303.4c).
/// </summary>
[CardName("Animate Dead")]
public static class AnimateDeadFactory
{
    public const string CardName = "Animate Dead";
    public const string PrintedManaCost = "{1}{B}";

    /// <summary>Printed oracle text — informational. NOT consumed by
    /// <see cref="AuraEnchantClauseParser"/> because "Enchant creature
    /// card in a graveyard" is a bespoke clause (the parser only handles
    /// the simple single-noun forms; see its xmldoc).</summary>
    public const string OracleText =
        "Enchant creature card in a graveyard.\n" +
        "When Animate Dead enters, if it's on the battlefield, it loses " +
        "\"enchant creature card in a graveyard\" and gains \"enchant " +
        "creature put onto the battlefield with Animate Dead\". Return " +
        "enchanted creature card to the battlefield under your control " +
        "and attach Animate Dead to it.\n" +
        "When Animate Dead leaves the battlefield, that creature's " +
        "controller sacrifices it.\n" +
        "Enchanted creature gets -1/-0.";

    /// <summary>
    /// Creates an Animate Dead with correct card identity only (no live
    /// continuous-effects / trigger wiring). Suitable for factory-shape
    /// / naming tests and the dispatcher path.
    /// </summary>
    public static Enchantment Create(Player owner)
        => Create(owner, continuousEffects: null, zoneService: null, eventBus: null, triggers: null);

    /// <summary>
    /// Creates a fully-wired Animate Dead. When
    /// <paramref name="continuousEffects"/> is supplied, the static
    /// -1/-0 boost (Layer 7c) is registered. When
    /// <paramref name="eventBus"/> and <paramref name="triggers"/> are
    /// supplied, the LTB sacrifice trigger is registered so it fires on
    /// <see cref="CardMovedEvent"/> with <see cref="ZoneType.Battlefield"/>
    /// in the <c>FromZone</c> slot.
    /// </summary>
    public static Enchantment Create(
        Player owner,
        ContinuousEffectsService? continuousEffects,
        ZoneService? zoneService,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(
            CardName,
            PrintedManaCost,
            supertypes: null,
            subtypes: new[] { CardSubtype.Aura });
        card.SetOwner(owner);
        card.SetController(owner);

        // -----------------------------------------------------------------
        // Static "-1/-0" — Layer 7c P/T modification (CR 613 Layer 7c).
        // The effect is gated on Animate Dead being on the battlefield
        // AND having a non-null AttachedTo (AttachedBoostEffect.IsActive).
        // -----------------------------------------------------------------
        if (continuousEffects != null)
        {
            continuousEffects.Register(
                PtEffects.AttachedBoost(card, power: -1, toughness: 0));
        }

        var reanimate = new TriggeredAbility(card, owner, Triggers.OnEnterBattlefieldSelf(card),
            effects: [new Effect("Return enchanted creature card and attach this Aura to it", async rc =>
            {
                var source = rc.Source ?? card;
                if (!rc.SourceIsStillThatPermanent(source) || source.Enchanted is not Permanent { Zone: ZoneType.Graveyard } host) return;
                await ZoneService.PutOntoBattlefieldAsync(host, rc.You(source), rc, ResolvingGame.Zones(rc, zoneService));
                if (host.Zone != ZoneType.Battlefield) return;
                source.LiveState.EnchantOnly = TrackedObject.Of(host);
                if (AuraEnchant.CanEnchant(source, host)) source.AttachAura(host);
            })]);
        card.AddAbility(reanimate);
        triggers?.RegisterTriggeredAbility(reanimate);

        // -----------------------------------------------------------------
        // LTB triggered ability — CR 603.6c / CR 603.10c.
        //   "When Animate Dead leaves the battlefield, that creature's
        //    controller sacrifices it."
        // Match any FromZone == Battlefield movement, regardless of
        // destination (CR 603.10c). v1 sacrifice = move attached creature
        // to its owner's graveyard via ZoneService when supplied.
        // -----------------------------------------------------------------
        var ltbCondition = new EventTriggerCondition<CardMovedEvent>(
            (e, _) => ReferenceEquals(e.Card, card)
                      && e.FromZone == ZoneType.Battlefield);

        var ltbEffect = Effect.WithContext(
            $"{CardName} — sacrifice attached creature on LTB (CR 701.16)",
            rc => SacrificeAttached(rc.SourceView(rc.Source ?? card).Status.EnchantOnly?.Current as Permanent, ResolvingGame.Zones(rc, zoneService)));

        var ltbAbility = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: ltbCondition,
            effects: new IEffect[] { ltbEffect },
            // CR 603.6d — LTB triggers see the permanent as it last
            // existed on the battlefield. Same shape as Spell Queller's
            // LTB trigger (Spell Queller factory).
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(ltbAbility);
        triggers?.RegisterTriggeredAbility(ltbAbility);

        return card;
    }

    /// <summary>Rule 303.4a. The resolving Aura spell enchants its graveyard target.</summary>
    public static SpellDefinition BuildSpellDefinition(
        Enchantment aura, IEnumerable<Player> graveyardSources, ZoneService? zoneService = null) =>
        AuraEnchant.Definition(OracleText)!;

    /// <summary>
    /// LTB sacrifice helper: when Animate Dead leaves the battlefield,
    /// the attached creature's controller sacrifices it (CR 701.16).
    /// v1: send the attached creature to its owner's graveyard via
    /// ZoneService (so dies-triggers / SBAs fire). No-op if no creature
    /// is currently attached or the attached creature already left
    /// (CR 603.10c — LTB sees the aura's last on-battlefield state, but
    /// the attached permanent may have moved before the sac resolves).
    /// </summary>
    private static void SacrificeAttached(Permanent? bearer, ZoneService? zoneService)
    {
        if (bearer == null) return;
        if (bearer.Zone != ZoneType.Battlefield) return;

        var bearerOwner = bearer.Owner ?? bearer.Controller;
        if (bearerOwner == null) return;

        if (zoneService != null)
        {
            zoneService.MoveCard(bearer, ZoneType.Battlefield, ZoneType.Graveyard, bearerOwner);
        }
        else
        {
            // The bearer's zone-owning Player owns the battlefield slot
            // (CR 110.2) — strip from controller's battlefield, drop into
            // owner's graveyard.
            var controllerZone = (bearer.Controller ?? bearerOwner).Zones.Battlefield;
            controllerZone.RemoveCard(bearer);
            bearerOwner.Zones.Graveyard.AddCard(bearer);
            bearer.SetZone(ZoneType.Graveyard);
        }
    }
}
