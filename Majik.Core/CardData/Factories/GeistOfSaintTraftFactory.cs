using Majik.Core.Combat;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Geist of Saint Traft (Innistrad, {1}{W}{U}).
///
/// Legendary Creature — Spirit Cleric 2/2. Oracle text:
///   "Hexproof.
///    Whenever Geist of Saint Traft attacks, create a tapped and attacking
///    4/4 white Angel creature token with flying."
///
/// ## Implemented (v1)
/// - 2/2 Legendary Creature — Spirit Cleric, mana cost {1}{W}{U}
///   (CR 205.4a — Legendary supertype; CR 205.3m Spirit + Cleric).
/// - <b>Hexproof</b> (CR 702.11) wired as a <see cref="KeywordAbility"/>
///   marker; the targeting validator denies opponent-controlled spells /
///   abilities from selecting Geist as a target (same shape as
///   <see cref="StripedRiverwinderFactory"/>).
/// - <b>Attack triggered ability</b> (CR 508.1f / CR 603.6a) wired via
///   <see cref="Triggers.OnAttackSelf"/> against
///   <see cref="CreatureAttacksEvent"/>. On resolution creates one
///   4/4 white Angel creature token with Flying that is tapped and
///   attacking (<see cref="Majik.Core.Combat.EntersAttacking"/>, CR 508.4),
///   and exiles it at end of combat (CR 511.2).
///
/// CR rule references: 205.4a (Legendary), 205.3m (Spirit / Cleric /
/// Angel subtypes), 702.9 (Flying), 702.11 (Hexproof),
/// 508.1f (per-attacker trigger), 111.4 / 111.6 (token creation).
/// </summary>
[CardName("Geist of Saint Traft")]
public static class GeistOfSaintTraftFactory
{
    public const string CardName = "Geist of Saint Traft";
    public const string PrintedManaCost = "{1}{W}{U}";
    public const int Power = 2;
    public const int Toughness = 2;
    public const int TokenPower = 4;
    public const int TokenToughness = 4;

    /// <summary>
    /// Construct Geist of Saint Traft with no live wiring. The attack
    /// trigger is attached to the card shape; token creation on
    /// resolution still goes through <see cref="TokenFactory"/> against
    /// the controller's battlefield. Suitable for dispatcher / shape
    /// tests + manual trigger.Effects.Execute() drives.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, zoneService: null);

    /// <summary>
    /// Construct Geist of Saint Traft with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">TriggerManager — when supplied the attack
    /// trigger is registered so a <see cref="CreatureAttacksEvent"/>
    /// matching Geist lands it on the stack automatically. May be null
    /// — the trigger is still attached to the card shape.</param>
    /// <param name="zoneService">Optional zone service so the token's
    /// ETB <see cref="CardMovedEvent"/> fires (Soul Warden etc.). Pass
    /// null for raw zone moves.</param>
    public static Creature Create(
        Player owner,
        Abilities.TriggerManager? triggers,
        Majik.Core.Services.ZoneService? zoneService = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Spirit, CardSubtype.Cleric });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.11 — Hexproof. KeywordAbility marker consumed by the
        // targeting validator (denies opponent-controlled spells /
        // abilities from selecting Geist as a target).
        card.AddAbility(new KeywordAbility("Hexproof", card, owner));

        // ----------------------------------------------------------------
        // "Whenever Geist of Saint Traft attacks, create a 4/4 white Angel
        // creature token with flying that's tapped and attacking. Exile that
        // token at end of combat." (CR 508.4, 511.2.)
        // ----------------------------------------------------------------
        var attackEffect = new Effect(
            $"{CardName}: create a tapped and attacking 4/4 white Angel, exiled at end of combat",
            async ctx =>
            {
                var controller = ctx.You(abilitySource);
                var angels = await EntersAttacking.CreateTokensAsync(ctx, controller, AngelSpec)
                    .ConfigureAwait(false);
                EntersAttacking.ExileAtEndOfCombat(ctx, abilitySource, controller, angels, ResolvingGame.Triggers(ctx, triggers));
            });

        var attackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[] { attackEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);

        return card;
    }

    /// <summary>CR 105 / 111.4 — "4/4 white Angel creature token with flying".</summary>
    private static TokenFactory.TokenSpec AngelSpec => new(
        Name: "Angel",
        Power: TokenPower,
        Toughness: TokenToughness,
        Subtypes: new[] { CardSubtype.Angel },
        Keywords: new[] { "Flying" },
        Colors: new[] { Majik.Core.ValueObjects.ManaColor.White });
}
