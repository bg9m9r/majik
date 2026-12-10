using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Kalitas, Traitor of Ghet (Oath of the Gatewatch,
/// {2}{B}{B}).
///
/// Legendary Creature — Vampire Warrior 3/4. Oracle text:
///   "Lifelink.
///    If a nontoken creature an opponent controls would die, exile it
///    instead and you create a 2/2 black Zombie creature token."
///
/// ## Implemented (v1)
///
/// - 3/4 Legendary Creature — Vampire Warrior, mana cost {2}{B}{B}.
/// - <b>Lifelink (CR 702.15)</b>: <see cref="KeywordAbility"/> marker;
///   combat helpers in <see cref="Majik.Core.Combat.CombatAbilities"/>
///   read the marker directly (same shape as
///   <see cref="VaultSkirgeFactory"/>).
/// - <b>Opponent-nontoken-dies trigger (CR 603.1 / CR 700.4)</b>:
///   ships as a triggered-after-death pair (exile from graveyard + spawn
///   token) rather than a true death-replacement effect. The engine does
///   not yet expose a "Battlefield → Graveyard, redirect to Exile +
///   side-effect" replacement primitive (see ZoneMoveIntent gap noted in
///   the planning doc), so we approximate via a triggered ability that
///   fires after the creature has already moved to its owner's graveyard
///   and re-routes it to exile. The visible outcome — the dying creature
///   ends up in exile and Kalitas's controller gets a 2/2 black Zombie —
///   matches the printed text in the common case (no Bloodghast /
///   Bloodsoaked Champion-style "from anywhere" graveyard triggers fire
///   in between because the creature passes through the graveyard for
///   only the triggered-ability evaluation window). Documented gap; the
///   replacement path is a follow-up once ZoneMoveIntent supports
///   redirect-with-side-effect.
///
///   Trigger gating:
///     * Battlefield → Graveyard of a Creature card,
///     * the dying card is NOT a token (CR 111.3 — "nontoken creature"),
///     * the dying card's last controller is NOT Kalitas's controller
///       (printed "an opponent controls"). Matches by Controller, not
///       Owner, so Threaten / Act of Treason-style temporary control
///       changes route correctly per CR 109.5.
///   ActiveZones = {Battlefield, Graveyard} so the trigger still matches
///   after <see cref="ZoneService"/> has stamped the card's Zone =
///   Graveyard before publishing the <see cref="CardMovedEvent"/>
///   (mirrors the Wurmcoil Engine / Matter Reshaper posture).
///
/// - <b>Resolution</b>: exile the just-died creature (move from its
///   owner's graveyard to its owner's exile zone) and create a 2/2
///   black Zombie creature token under Kalitas's controller via
///   <see cref="TokenFactory.CreateOnBattlefield"/>. The exile step
///   gates on the dying card still being in its owner's graveyard at
///   resolution time (CR 608.2 — "do as much as you can"); if some
///   other effect already moved the card the trigger silently drops the
///   exile step and still spawns the Zombie (printed text uses "and",
///   not "if you do" — the token half is not conditional on the exile
///   succeeding in v1).
///
/// ## Deferred (v1 gaps)
///
/// - <b>True replacement effect</b>: the printed "would die, exile it
///   instead" is a replacement effect (CR 614.6 — "redirection effects").
///   v1 ships as a triggered-after-death approximation; this means
///   dies-trigger payoffs that look at the dying creature's
///   graveyard-state (Bloodghast, Bloodsoaked Champion) will see the
///   creature in the graveyard for one trigger-evaluation window before
///   Kalitas re-routes it to exile. Real Kalitas would prevent the
///   graveyard touch entirely.
/// - <b>"You create" attribution</b>: the printed text reads "you create
///   a 2/2 black Zombie" — token creation is attributed to Kalitas's
///   controller (the trigger's controller per CR 603.1), which v1
///   already routes correctly via the closure capturing
///   <paramref name="owner"/>.
/// </summary>
[CardName("Kalitas, Traitor of Ghet")]
public static class KalitasTraitorOfGhetFactory
{
    public const string CardName = "Kalitas, Traitor of Ghet";
    public const string PrintedManaCost = "{2}{B}{B}";
    public const int Power = 3;
    public const int Toughness = 4;

    /// <summary>Mana cost of the "{2}{B}, Sacrifice another Vampire or
    /// Zombie: Put two +1/+1 counters on Kalitas" activated ability.</summary>
    public const string PumpActivationCost = "{2}{B}";

    /// <summary>+1/+1 counters placed by the pump activated ability.</summary>
    public const int PumpCounters = 2;

    /// <summary>
    /// Construct Kalitas with no live runtime services. The triggered
    /// ability is attached to the card shape so dispatcher / structural
    /// tests can observe it; the exile + token effect mutates raw zones
    /// when no <see cref="ZoneService"/> is supplied. For end-to-end
    /// bus-driven firing pass the runtime overload.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, zoneService: null, eventBus: null, triggers: null);

    /// <summary>
    /// Construct Kalitas with optional runtime services. When
    /// <paramref name="triggers"/> is supplied the dies trigger registers
    /// so a qualifying <see cref="CardMovedEvent"/> automatically queues
    /// the exile + token effect on the stack.
    /// </summary>
    public static Creature Create(
        Player owner,
        ZoneService? zoneService,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Vampire, CardSubtype.Warrior });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.15 — Lifelink marker. Combat-side reads via
        // CombatAbilities; the marker keeps the keyword scan surface
        // uniform with Vault Skirge / Heliod's Sun-Crowned anointee.
        card.AddAbility(new KeywordAbility("Lifelink", card, owner));

        // ----------------------------------------------------------------
        // Opponent-nontoken-creature-dies trigger — CR 603.1 / CR 700.4.
        //   "If a nontoken creature an opponent controls would die,
        //    exile it instead and you create a 2/2 black Zombie creature
        //    token."
        //
        // v1 approximation: triggered-after-death (exile from graveyard
        // + spawn token) — see factory xmldoc for the replacement-effect
        // gap. The trigger predicate gates on the dying card's last
        // controller being an opponent of Kalitas's controller; the
        // resolve body re-routes the card to exile and creates the
        // Zombie under Kalitas's controller.
        //
        // ActiveZones = {Battlefield, Graveyard} — mirrors the
        // Matter Reshaper / Wurmcoil posture; the trigger's zone-guard
        // must still match after ZoneService has stamped Zone =
        // Graveyard before publishing the CardMovedEvent (CR 603.6d
        // "looks back").
        // ----------------------------------------------------------------
        // Capture the dying card for the resolve body so we can re-route
        // it from graveyard → exile after the trigger goes on the stack.
        // Boxed in a single-element array so the closure can rebind it
        // (mirrors EidolonOfTheGreatRevel's pending-caster pattern).
        var pendingDying = new ICard?[] { null };

        var diesCondition = new EventTriggerCondition<CardMovedEvent>((e, ability) =>
        {
            // Battlefield → Graveyard.
            if (e.FromZone != ZoneType.Battlefield) return false;
            if (e.ToZone != ZoneType.Graveyard) return false;

            // Creature, nontoken (CR 111.3).
            if (!e.LkiHasType(CardType.Creature)) return false;
            if (e.DepartedCard is Permanent perm && perm.IsToken) return false;

            // "An opponent controls" — the dying card's last controller
            // is not Kalitas's controller. Reads .Controller so
            // Threaten / Act of Treason temporary control changes route
            // correctly per CR 109.5 (the new controller's creature
            // dying counts as theirs).
            if (ReferenceEquals(e.DepartedCard, abilitySource)) return false; // not an opponent's creature
            if (ReferenceEquals(e.LkiController, Triggers.You(ability, owner))) return false; // CR 603.2, 109.5, 603.10a

            pendingDying[0] = e.ArrivedCard;
            return true;
        });

        var diesEffect = Effect.WithContext(
            $"{CardName}: exile dying opponent's creature + create 2/2 black Zombie",
            rc =>
            {
                var zoneServiceInPlay = ResolvingGame.Zones(rc, zoneService);
                var dying = pendingDying[0];
                pendingDying[0] = null;

                // Exile step — gate on the card still being in its
                // owner's graveyard (CR 608.2 — "do as much as you can").
                if (dying != null)
                {
                    var dyingOwner = dying.Owner;
                    if (dyingOwner != null
                        && dying.Zone == ZoneType.Graveyard
                        && dyingOwner.Zones.Graveyard.GetCards().Contains(dying))
                    {
                        if (zoneServiceInPlay != null)
                        {
                            zoneServiceInPlay.MoveCard(
                                dying, ZoneType.Graveyard, ZoneType.Exile);
                        }
                        else
                        {
                            dyingOwner.Zones.Graveyard.RemoveCard(dying);
                            dyingOwner.Zones.Exile.AddCard(dying);
                            dying.SetZone(ZoneType.Exile);
                        }
                    }
                }

                // Token half — "and you create a 2/2 black Zombie
                // creature token." Printed text uses "and", not "if you
                // do"; the token spawn is not conditional on the exile
                // succeeding in v1 (matches "do as much as you can"
                // semantics).
                var spec = new TokenFactory.TokenSpec(
                    Name: "Zombie",
                    Power: 2,
                    Toughness: 2,
                    Subtypes: new[] { CardSubtype.Zombie },
                    // CR 105 / CR 111.4 — printed "2/2 black Zombie".
                    Colors: new[] { ManaColor.Black });

                TokenFactory.CreateOnBattlefield(spec, rc.You(abilitySource), zoneServiceInPlay); // CR 109.5: "you" create it
            });

        var diesTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: diesCondition,
            effects: new IEffect[] { diesEffect },
            // ActiveZones = Battlefield + Graveyard (Wurmcoil posture).
            // Kalitas itself lives on the battlefield; the trigger
            // observes opponent-creature deaths so the source's own
            // zone state isn't directly tested, but the wider zone set
            // keeps the registration consistent with the rest of the
            // dies-trigger family (Matter Reshaper, Wurmcoil Engine).
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Graveyard });

        card.AddAbility(diesTrigger);
        triggers?.RegisterTriggeredAbility(diesTrigger);

        // ----------------------------------------------------------------
        // Activated ability — CR 602.1.
        //   "{2}{B}, Sacrifice another Vampire or Zombie:
        //    Put two +1/+1 counters on Kalitas."
        // Cost = ManaCostCost("{2}{B}") + a filtered sacrifice (another —
        // i.e. NOT Kalitas itself — Vampire OR Zombie the controller
        // controls). Effect = place two +1/+1 counters on Kalitas
        // (CR 122 / CR 121.6).
        //
        // RE-SOURCE-SAFE (agatha-kalitas-sac-counter-exile-rider-rebind):
        //   * EFFECT — reads the live ResolutionContext.Source (the ability's
        //     own source at resolution) rather than capturing `card`, so when
        //     Agatha's Soul Cauldron re-homes the ability the two +1/+1
        //     counters land on the BEARER, never the exiled Kalitas. Falls
        //     back to `card` only on the context-less legacy sync path. This
        //     is the self-counter-on-bearer reconstructable shape shared with
        //     Arcbound Ravager / Steel Overseer.
        //   * COST — the "Sacrifice another Vampire or Zombie" exclusion now
        //     captures `card` EXPLICITLY via the SacrificeFilteredCost
        //     excludeSelf seam (IRebindableCost), so RebindTo re-homes the
        //     "another" exclusion onto the new bearer — the bearer can't
        //     sacrifice ITSELF, but the original Kalitas becomes a legal
        //     sacrifice for the bearer's copy (CR 707.2 / 701.16). The mana
        //     cost carries no source and passes through unchanged.
        //   * rebindSafe: true — every effect reads its subject off the
        //     context and every source-capturing cost re-homes, so the whole
        //     ability is SOUND to RebindTo (the Agatha grant gates on this).
        // ----------------------------------------------------------------
        var pumpEffect = new Effect(
            $"{CardName}: put two +1/+1 counters on self",
            ctx =>
            {
                var subject = (ctx.Source as Permanent) ?? abilitySource;
                CountersService.Add(subject, CounterType.PlusOnePlusOne, PumpCounters);
                return ValueTask.CompletedTask;
            });

        var pumpAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost(PumpActivationCost),
                new SacrificeFilteredCost(
                    p => p.HasSubtype(CardSubtype.Vampire) || p.HasSubtype(CardSubtype.Zombie),
                    "sacrifice another Vampire or Zombie",
                    eventBus,
                    excludeSelf: card),
            },
            effects: new IEffect[] { pumpEffect },
            rebindSafe: true);

        card.AddAbility(pumpAbility);

        return card;
    }
}
