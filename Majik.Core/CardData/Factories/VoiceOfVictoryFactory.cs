using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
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
/// - <b>Mobilize 2 (CR 508.3g)</b> — an
///   <see cref="Triggers.OnAttackSelf"/> <see cref="TriggeredAbility"/>
///   that, on resolution:
///     1. Creates two 1/1 red Warrior creature tokens via
///        <see cref="TokenFactory.CreateOnBattlefield"/>.
///     2. Splices each token into the in-progress combat as a token that
///        is already <b>tapped and attacking</b> the same defender as Voice
///        of Victory, via the new
///        <see cref="CombatManager.AddTappedAndAttackingToken"/> combat
///        primitive (CR 508.3 — enters tapped; CR 508.4 — attacking the
///        same player/planeswalker). Because the tokens are "put onto the
///        battlefield attacking" rather than "declared" as attackers, they
///        do NOT re-trigger Mobilize or other "whenever a creature attacks"
///        abilities (CR 508.3g).
///     3. Registers a <see cref="DelayedTriggeredAbility"/> (CR 603.7) that
///        sacrifices the two tokens at the start of the next end step
///        (CR 500.4 / CR 701.16). The trigger fence-checks
///        <c>e.Timestamp &gt; resolvedAt</c> so the current end step (if
///        any) doesn't trip it (mirrors Sneak Attack / Through the Breach).
///
/// ## Deferred (v1 gaps)
/// - <b>Summoning-sickness on the spliced tokens</b>: the printed tokens
///   enter "tapped and attacking" and are exempt from summoning sickness
///   for the purpose of attacking this turn (they're already attacking).
///   <see cref="TokenFactory.CreateOnBattlefield"/> stamps
///   <c>HasSummoningSickness = true</c>; the combat splice does not consult
///   that flag (the tokens are in the attacker set regardless), so combat
///   damage this turn is correct. Activated-ability / tap-cost uses of the
///   tokens this turn would incorrectly see them as sick — a follow-up can
///   clear the flag when splicing. Same posture as Geist of Saint Traft's
///   Angel note.
/// - <b>No-combat fallback</b>: if the Mobilize trigger somehow resolves
///   with no combat in progress (no <see cref="CombatManager"/> supplied,
///   or combat already ended), the tokens still enter the battlefield
///   (untapped, not attacking) — the "tapped and attacking" fidelity
///   requires a live combat to splice into.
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
        ctx.RestrictCastingWhileOnBattlefield(card, () =>
        {
            var token = new object();
            var me = CardBuildContext.ControllerOf(card);
            foreach (var opp in s.Players().Where(p => !ReferenceEquals(p, me)))
                CastingRestrictions.AddCannotCastAnySpell(token, opp, duringTurnOf: me);
            return () => CastingRestrictions.RemoveCannotCastAnySpell(token);
        });
        return card;
    }

    /// <summary>
    /// Construct Voice of Victory with no live runtime wiring. The Mobilize
    /// trigger is attached to the card shape; its resolution creates plain
    /// battlefield tokens (no combat splice, no delayed sac) and the static
    /// is inert (no opponent resolver / event bus). Suitable for dispatcher /
    /// shape tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, combat: null);

    /// <summary>
    /// Construct Voice of Victory with its Mobilize wiring supplied by hand.
    /// The casting restriction needs a game (<see cref="Create(CardBuildContext)"/>).
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">When supplied, the Mobilize attack trigger is
    /// registered, as is the delayed end-step sacrifice.</param>
    /// <param name="combat">When supplied, the Mobilize tokens are spliced
    /// into the in-progress combat tapped and attacking
    /// (<see cref="CombatManager.AddTappedAndAttackingToken"/>).</param>
    internal static Creature Create(
        Player owner,
        TriggerManager? triggers,
        CombatManager? combat)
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
        Majik.Core.Keywords.MobilizeHelper.AttachTo(card, MobilizeCount, triggers, combat);

        return card;
    }
}
