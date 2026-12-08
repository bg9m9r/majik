using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Batterskull (New Phyrexia, {5}).
///
/// Artifact — Equipment. Oracle text:
///   "Living weapon (When this Equipment enters, create a 0/0 black Germ
///    creature token, then attach this to it.)"
///   "Equipped creature gets +4/+4 and has vigilance and lifelink."
///   "{3}: Return Batterskull to its owner's hand."
///
/// ## Implementation
///
/// - <b>Living weapon (CR 702.91)</b>: an ETB trigger on Batterskull
///   itself that creates a 0/0 black Germ creature token under the
///   equipment's controller and immediately attaches Batterskull to it.
///   Wired as <see cref="TriggeredAbility"/> over
///   <see cref="Triggers.OnEnterBattlefieldSelf"/>; the spawned token
///   routes through <see cref="TokenFactory.CreateOnBattlefield"/> so
///   <see cref="CardMovedEvent"/> fires for downstream ETB listeners
///   (Soul Warden, etc.). The Germ is black via
///   <see cref="TokenFactory.TokenSpec.Colors"/>; subtypes include
///   <see cref="CardSubtype.Germ"/>. The token enters as a 0/0 — without
///   the boost, it would immediately die to the SBA loop (CR 704.5f);
///   the Layer-7c boost below is what keeps it alive once attached.
/// - <b>Static "equipped creature gets +4/+4"</b>: registered via
///   <see cref="Majik.Core.Effects.PtEffects.AttachedBoost"/> at Layer 7c (CR 613 Layer 7c).
///   Mirrors <see cref="SwordOfFireAndIceFactory"/> /
///   <see cref="HammerOfNazahnFactory"/>. The boost reads
///   <see cref="Permanent.AttachedTo"/> dynamically, so re-equipping
///   transfers the +4/+4 without re-registration.
/// - <b>Vigilance + lifelink grants (CR 702.20 / 702.15, CR 613.1f)</b>: two
///   <see cref="GrantAbilityEffect"/> instances re-project
///   <see cref="KeywordAbility"/>("Vigilance") /
///   <see cref="KeywordAbility"/>("Lifelink") onto the live equipped creature
///   each layer pass. The boost and both grants are made as Batterskull enters
///   the battlefield and gone as it leaves (CR 611.3a).
/// - <b>{3}: Return Batterskull to its owner's hand</b> (CR 602.1) —
///   activated ability (instant-speed). Cost is <c>{3}</c>. On
///   resolution, Batterskull moves from the battlefield to its owner's
///   hand via raw zone moves; the equipment LTBs the battlefield
///   (CR 704.5n unattaches the Germ via the existing zone-move
///   pipeline, and the now-unboosted 0/0 Germ dies to SBAs on the next
///   loop). This is the entire reason Batterskull is the card it is —
///   bounce-and-replay dodges artifact destruction and gives the
///   lifelinker a recurring presence.
/// - <b>Equip {5}</b>: wait — Batterskull's printed equip cost is
///   actually {5} per Scryfall, NOT in the task brief. The brief omits
///   the equip cost (oracle on Scryfall reads "Equip {5}"); we wire
///   <see cref="EquipActivatedAbility"/> with that cost via the standard
///   Puresteel zero-cost provider hook.
///
/// ## Entry points
///
/// - <see cref="Create(CardBuildContext)"/> — what a game builds: everything.
/// - <see cref="Create(Player)"/> — the shape, living weapon, return and equip;
///   the static boost and grants need a game.
///
/// ## Deferred
///
/// - <b>Attach-target prompt</b> for Equip — v1 picks the first
///   controller-side creature deterministically.
/// </summary>
[CardName("Batterskull")]
public static class BatterskullFactory
{
    public const string CardName = "Batterskull";
    public const string Cost = "{5}";
    public const string EquipCost = "{5}";
    public const string ReturnCost = "{3}";

    /// <summary>Batterskull as a game builds it.</summary>
    public static Artifact Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var owner = ctx.Owner;
        var card = Create(owner);

        // "Equipped creature gets +4/+4 and has vigilance and lifelink."
        // (CR 611.3a, 613.1f, 613.4c). The effects read card.AttachedTo when
        // they apply, so re-equipping moves them.
        ctx.ContinuousEffectWhileOnBattlefield(card, () => PtEffects.AttachedBoost(card, power: 4, toughness: 4));
        foreach (var keyword in new[] { "Vigilance", "Lifelink" })
        {
            ctx.ContinuousEffectWhileOnBattlefield(card, () => new GrantAbilityEffect(
                source: card,
                targetSelector: () => card.AttachedTo,
                abilityFactory: bearer => new KeywordAbility(keyword, bearer, bearer.Controller ?? owner)));
        }
        return card;
    }

    /// <summary>The printed shape and the card's own abilities, with no game to
    /// hold the statics.</summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Artifact(
            name: CardName,
            manaCost: Cost,
            subtypes: new[] { CardSubtype.Equipment });

        card.SetOwner(owner);
        card.SetController(owner);

        // --------------------------------------------------------------
        // Living weapon — CR 702.91 / CR 603.6a.
        //   "When Batterskull enters, create a 0/0 black Germ creature
        //    token, then attach Batterskull to it."
        // Wired as an ETB-self trigger that builds the Germ token via
        // TokenFactory.CreateOnBattlefield and immediately attaches the
        // equipment. The Germ is 0/0; the equipped +4/+4 brings it to 4/4
        // once attached, so it survives SBAs (CR 704.5f).
        // --------------------------------------------------------------
        var livingWeaponEffect = Effect.WithContext(
            $"{CardName}: living weapon — create 0/0 black Germ + attach",
            rc =>
            {
                // CR 113.7a, 603.6a — the ability resolves even if its source has left the battlefield.
                var ctrl = card.Controller ?? owner;

                var spec = new TokenFactory.TokenSpec(
                    Name: "Germ",
                    Power: 0,
                    Toughness: 0,
                    Subtypes: new[] { CardSubtype.Phyrexian, CardSubtype.Germ },
                    Colors: new[] { ManaColor.Black });

                var germ = TokenFactory.CreateOnBattlefield(spec, ctrl, ResolvingGame.Zones(rc, null));
                // CR 702.92a — the Germ is created even if the Equipment has left; it
                // is attached only if the Equipment is still on the battlefield.
                if (card.Zone == ZoneType.Battlefield) card.AttachTo(germ);
            });

        var livingWeaponTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { livingWeaponEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(livingWeaponTrigger);

        // --------------------------------------------------------------
        // Activated ability — "{3}: Return Batterskull to its owner's
        //   hand." (CR 602.1, instant speed.)
        // Bounce primitive — same shape as Aether Spellbomb's
        // BounceToOwnersHand but targeting self. Idempotent: a
        // double-execution after Batterskull has already left the
        // battlefield no-ops.
        // --------------------------------------------------------------
        var bounceEffect = new Effect(
            $"{CardName}: return to owner's hand",
            () =>
            {
                if (card.Zone != ZoneType.Battlefield) return;
                var holder = card.Controller ?? owner;

                // CR 704.5n — equipment leaving the battlefield
                // unattaches via the standard zone-move pipeline.
                // Permanent.Unattach is invoked defensively here so
                // the AttachedTo edge is dropped even on the shape-only
                // path where there's no ZoneService to publish the
                // move event.
                card.Unattach();

                holder.Zones.Battlefield.RemoveCard(card);
                owner.Zones.Hand.AddCard(card);
                card.SetZone(ZoneType.Hand);
            });

        var bounceAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(ReturnCost) },
            effects: new IEffect[] { bounceEffect });

        card.AddAbility(bounceAbility);

        // --------------------------------------------------------------
        // Equip {5} — activated ability (CR 702.6) via the shared
        // EquipActivatedAbility primitive. Threads the Puresteel
        // zero-cost provider hook for parity with the rest of the
        // equipment cycle.
        // --------------------------------------------------------------
        var equipAbility = new EquipActivatedAbility(
            source: card,
            cost: EquipCost,
            costProvider: PuresteelPaladinFactory.ZeroEquipCostProvider);

        card.AddAbility(equipAbility);

        return card;
    }
}
