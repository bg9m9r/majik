using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Hanweir Garrison (Eldritch Moon, {2}{R}).
///
/// Creature — Human Soldier, 2/3. Oracle text:
///   "Whenever this creature attacks, create two 1/1 red Human creature
///    tokens that are tapped and attacking.
///    (Melds with Hanweir Battlements.)"
///
/// ## Implemented (v1)
/// - 2/3 red Human Soldier at {2}{R}, owner / controller wired
///   (CR 105 — red from the {R} pip).
/// - <b>"Whenever this creature attacks, create two 1/1 red Human creature
///   tokens that are tapped and attacking" (CR 508.3g)</b> — an
///   <see cref="Triggers.OnAttackSelf"/> <see cref="TriggeredAbility"/> that,
///   on resolution, creates two tapped and attacking 1/1 red Human tokens
///   (<see cref="EntersAttacking"/>, CR 508.4). They were never declared, so
///   they do not trigger "whenever a creature attacks".
///
/// ## Deferred (v1 gaps)
/// - <b>Meld with Hanweir Battlements</b> (CR 712 — meld cards). The reminder
///   text "(Melds with Hanweir Battlements.)" is not modelled; meld is a
///   not-yet-built mechanic. The standalone Garrison is fully functional on
///   its own; only the meld-into-Hanweir, the Writhing Township side is
///   absent. No other card in the modelled pool references the meld, so this
///   is observationally inert here.
/// </summary>
[CardName("Hanweir Garrison")]
public static class HanweirGarrisonFactory
{
    public const string CardName = "Hanweir Garrison";
    public const string PrintedManaCost = "{2}{R}";
    public const int Power = 2;
    public const int Toughness = 3;

    /// <summary>Two 1/1 red Human tokens per attack.</summary>
    public const int TokenCount = 2;
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    /// <summary>
    /// Construct Hanweir Garrison with no live runtime wiring. The attack
    /// trigger is attached to the card shape but not registered. Suitable for
    /// dispatcher / shape tests.
    /// </summary>
    public static Creature Create(Player owner)
        => Create(owner, triggers: null);

    /// <summary>
    /// Construct Hanweir Garrison with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">When supplied, the attack trigger is registered
    /// so a <see cref="CreatureAttacksEvent"/> for the Garrison lands it on the
    /// stack automatically.</param>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Soldier });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 508.3g — "Whenever this creature attacks, create two 1/1 red
        // Human creature tokens that are tapped and attacking."
        var tokenEffect = new Effect(
            $"{CardName}: create {TokenCount} tapped & attacking 1/1 red Humans",
            ctx => ResolveTokenRiderAsync(ctx, abilitySource, owner));

        var tokenTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[] { tokenEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(tokenTrigger);
        triggers?.RegisterTriggeredAbility(tokenTrigger);

        return card;
    }

    /// <summary>"Create two 1/1 red Human creature tokens that are tapped and
    /// attacking" (CR 508.4, through <see cref="EntersAttacking"/>).</summary>
    private static async ValueTask ResolveTokenRiderAsync(ResolutionContext ctx, Permanent source, Player owner)
    {
        // CR 111.4 — two 1/1 red Human creature tokens.
        var spec = new TokenFactory.TokenSpec(
            Name: "Human",
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Human },
            Keywords: null,
            Colors: new[] { ManaColor.Red });

        await EntersAttacking.CreateTokensAsync(ctx, ctx.You(source), spec, TokenCount)
            .ConfigureAwait(false);
    }
}
