using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Brimaz, King of Oreskos (Born of the Gods, {1}{W}{W}).
///
/// Legendary Creature — Cat Soldier 3/4. Oracle text (verified against
/// Scryfall):
///   "Vigilance
///    Whenever Brimaz attacks, create a 1/1 white Cat Soldier creature token
///    with vigilance that's attacking.
///    Whenever Brimaz blocks a creature, create a 1/1 white Cat Soldier
///    creature token with vigilance that's blocking that creature."
///
/// ## Implementation
///
/// - 3/4 Legendary white Cat Soldier, mana cost {1}{W}{W}.
/// - <b>Vigilance (CR 702.21)</b>: a <see cref="KeywordAbility"/> marker, read
///   by the combat tap path.
/// - <b>Attack token rider (CR 508.4)</b>: a <see cref="TriggeredAbility"/> on
///   <see cref="Triggers.OnAttackSelf"/> that creates a 1/1 white Cat Soldier
///   token with vigilance, attacking (<see cref="EntersAttacking"/>). The card
///   says only "attacking", so it is untapped.
/// - <b>Block token rider (CR 509.4)</b>: a <see cref="TriggeredAbility"/> on
///   <see cref="Triggers.OnBlockSelf"/> that creates the same token blocking the
///   attacker Brimaz blocked (it travels on <see cref="CreatureBlocksEvent"/>
///   and is captured by the trigger's condition),
///   via <see cref="EntersAttacking.Block"/>.
/// </summary>
[CardName("Brimaz, King of Oreskos")]
public static class BrimazKingOfOreskosFactory
{
    public const string CardName = "Brimaz, King of Oreskos";
    public const string PrintedManaCost = "{1}{W}{W}";
    public const int Power = 3;
    public const int Toughness = 4;
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    /// <summary>1/1 white Cat Soldier token with vigilance.</summary>
    private static TokenFactory.TokenSpec CatSoldierSpec() => new(
        Name: "Cat Soldier",
        Power: TokenPower,
        Toughness: TokenToughness,
        Subtypes: new[] { CardSubtype.Cat, CardSubtype.Soldier },
        Keywords: new[] { "Vigilance" },
        Colors: new[] { ManaColor.White });

    /// <summary>
    /// Construct Brimaz with no live runtime wiring (the dispatch target).
    /// Both attack and block riders are attached to the card shape;
    /// outside a combat the tokens enter neither attacking nor blocking.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, zones: null);

    /// <summary>
    /// Construct Brimaz with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">When supplied, both riders are registered so the
    /// matching <see cref="CreatureAttacksEvent"/> / <see cref="CreatureBlocksEvent"/>
    /// land them on the stack automatically.</param>
    /// <param name="zones">When supplied, tokens are created through the
    /// ZoneService so their ETB <see cref="CardMovedEvent"/> fires.</param>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers,
        ZoneService? zones)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Cat, CardSubtype.Soldier });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);
        card.AddSupertype(CardSupertype.Legendary);

        // CR 702.21 — Vigilance keyword marker.
        card.AddAbility(new KeywordAbility("Vigilance", card, owner));

        // ----------------------------------------------------------------
        // CR 508.3g — "Whenever Brimaz attacks, create a 1/1 white Cat Soldier
        // creature token with vigilance that's attacking."
        // ----------------------------------------------------------------
        // "attacking", not "tapped and attacking": the Cat enters untapped.
        var attackEffect = new Effect(
            $"{CardName}: create a 1/1 white Cat Soldier (vigilance) attacking",
            async ctx => await EntersAttacking.CreateTokensAsync(
                ctx, ctx.You(abilitySource), CatSoldierSpec(), tapped: false).ConfigureAwait(false));

        var attackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[] { attackEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);

        // ----------------------------------------------------------------
        // CR 509.1h — "Whenever Brimaz blocks a creature, create a 1/1 white
        // Cat Soldier creature token with vigilance that's blocking that
        // creature." The blocked attacker travels on CreatureBlocksEvent; the
        // condition captures it so the effect knows which attacker the new
        // token blocks (mirrors OracleTriggeredAbilityBinder's captured-event
        // pattern).
        // ----------------------------------------------------------------
        Permanent? capturedBlockedAttacker = null;

        var blockEffect = Effect.WithContext(
            $"{CardName}: create a 1/1 white Cat Soldier (vigilance) blocking that creature",
            ctx =>
            {
                var token = TokenFactory.CreateOnBattlefield(
                    CatSoldierSpec(), ctx.You(abilitySource), ResolvingGame.Zones(ctx, zones));
                // CR 509.4 — the Cat is blocking the attacker Brimaz blocked.
                var blocked = capturedBlockedAttacker;
                if (blocked != null)
                {
                    EntersAttacking.Block(token, blocked);
                }
            });

        var blockCondition = new EventTriggerCondition<CreatureBlocksEvent>((e, _) =>
        {
            if (!ReferenceEquals(e.Blocker, abilitySource)) return false;
            capturedBlockedAttacker = e.BlockedAttacker;
            return true;
        });

        var blockTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: blockCondition,
            effects: new IEffect[] { blockEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(blockTrigger);
        triggers?.RegisterTriggeredAbility(blockTrigger);

        return card;
    }
}
