using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Voice of Victory (Tarkir: Dragonstorm, {1}{W}).
///
/// Creature — Human Bard, 1/3. Oracle text:
///   "Mobilize 2 (Whenever this creature attacks, create two tapped and
///    attacking 1/1 red Warrior creature tokens. Sacrifice them at the
///    beginning of the next end step.)
///    Your opponents can't cast spells during your turn."
///
/// ## Implemented (v1)
/// - 1/3 white Human Bard at {1}{W}, owner / controller wired (CR 105 —
///   white from the {W} pip).
/// - <b>Static "Your opponents can't cast spells during your turn"
///   (CR 601.3)</b> — registered while the card is on the battlefield, limited
///   to its controller's turns
///   (<see cref="CastingRestrictions.AddCannotCastAnySpell"/>).
/// - <b>Mobilize 2 (CR 702.181)</b> — the shared
///   <see cref="Majik.Core.Keywords.MobilizeHelper"/>: two tapped and attacking
///   1/1 red Warrior tokens (<see cref="Majik.Core.Combat.EntersAttacking"/>,
///   CR 508.4), sacrificed at the next end step (CR 603.7).
/// </summary>
[CardName("Voice of Victory")]
public static class VoiceOfVictoryFactory
{
    public const string CardName = "Voice of Victory";
    public const string PrintedManaCost = "{1}{W}";
    public const int Power = 1;
    public const int Toughness = 3;

    /// <summary>Mobilize 2 — two 1/1 red Warrior tokens per attack.</summary>
    public const int MobilizeCount = 2;
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    /// <summary>
    /// #4415 — the card as a game builds it: while it is on the battlefield
    /// (CR 611.3a) its controller's opponents can't cast spells during that
    /// player's turns, the turn it enters included.
    /// </summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var s = ctx.Services;
        var card = Create(ctx.Owner);
        Permanent source = card;
        ctx.RestrictCastingWhileOnBattlefield(card, () =>
        {
            var token = new object();
            var me = CardBuildContext.ControllerOf(source);
            foreach (var opp in s.Players().Where(p => !ReferenceEquals(p, me)))
                CastingRestrictions.AddCannotCastAnySpell(token, opp, duringTurnOf: me);
            return () => CastingRestrictions.RemoveCannotCastAnySpell(token);
        });
        return card;
    }

    /// <summary>
    /// Construct Voice of Victory with no live runtime wiring. The Mobilize
    /// trigger is attached to the card shape but not registered. Suitable for
    /// dispatcher / shape tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null);

    /// <summary>
    /// Construct Voice of Victory with its Mobilize wiring supplied by hand.
    /// The casting restriction needs a game (<see cref="Create(CardBuildContext)"/>).
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">When supplied, the Mobilize attack trigger is
    /// registered, as is the delayed end-step sacrifice.</param>
    internal static Creature Create(
        Player owner,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Bard });

        card.SetOwner(owner);
        card.SetController(owner);

        // --------------------------------------------------------------------
        // Mobilize 2 (CR 702.170): "Whenever this creature attacks, create two
        // tapped and attacking 1/1 red Warrior creature tokens. Sacrifice
        // them at the beginning of the next end step." Delegated to the shared
        // reusable mechanic in Majik.Core/Keywords/MobilizeHelper.cs.
        // --------------------------------------------------------------------
        Majik.Core.Keywords.MobilizeHelper.AttachTo(card, MobilizeCount, triggers);

        return card;
    }
}
