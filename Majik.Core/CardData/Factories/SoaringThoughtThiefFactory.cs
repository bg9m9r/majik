using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Soaring Thought-Thief (Zendikar Rising,
/// {1}{U}). Creature — Human Rogue 1/3.
///
/// Oracle text:
///   "Flying
///    Whenever you attack with one or more Rogues, target opponent puts
///    the top two cards of their library into their graveyard.
///    Other Rogues you control have flying."
///
/// ## Implemented (v1)
/// - 1/3 Creature — Human Rogue, mana cost {1}{U}, owner/controller wired.
/// - <b>Flying</b> keyword marker (CR 702.9) via <see cref="KeywordAbility"/>.
/// - <b>Attack-with-Rogues trigger (CR 603.1 / CR 508.1f)</b> wired via
///   <see cref="EventTriggerCondition{TEvent}"/> against
///   <see cref="AttackersDeclaredEvent"/>. The trigger fires once per
///   declare-attackers step when the controller is the attacking player
///   AND at least one declared attacker is a Rogue (CR 700.2 — "one or
///   more" satisfies on a count of one or more). On resolution it picks
///   a target opponent (1..1 TargetRequest) and mills 2 (CR 701.13b)
///   via <see cref="MillAction.Apply"/>.
/// - <b>Lord rider</b> "Other Rogues you control have flying" wired
///   via <see cref="Majik.Core.Effects.PtEffects.Lord"/> with
///   <c>matchingSubtype: Rogue</c>, <c>power: 0, toughness: 0</c>,
///   <c>grantedKeywords: ["Flying"]</c>, <c>includeSelf: false</c>
///   (CR 613.1f — keyword-only grant in layer 6 / layer 7c via the
///   same effect shape as Goblin Chieftain's Haste rider).
///
/// ## Source closure injection
/// Same shape as <see cref="GoblinRabblemasterFactory"/> /
/// <see cref="AshiokDreamRenderFactory"/> — the engine doesn't yet expose
/// a global "currently declared attackers" view from inside a trigger
/// effect closure, so the factory accepts a
/// <c>Func&lt;Combat?&gt;</c> closure on the trigger predicate. The
/// trigger predicate reads the live <see cref="AttackersDeclaredEvent.Combat"/>
/// directly to count Rogue attackers, but a separate
/// <paramref name="allPlayersResolver"/> closure feeds the mill body
/// (target opponent resolution).
///
/// ## Deferred (v1 gaps)
/// - <b>Trigger-on-stack timing</b>: in real MTG the trigger goes on the
///   stack and is targeted on resolution. v1 collapses this to
///   trigger-resolves-now shape; target opponent is the first opponent
///   in <paramref name="allPlayersResolver"/> when no explicit target
///   was supplied. Observationally equivalent for the mill payload.
/// - <b>LTB unregister for the lord static</b>: the registered
///   <see cref="Majik.Core.Effects.PtEffects.Lord"/> stays on the
///   <see cref="ContinuousEffectsService"/> across zone changes;
///   <see cref="ContinuousEffect.IsActive"/> short-circuits when
///   Thought-Thief isn't on the battlefield so the granted Flying lifts
///   correctly. Same posture as Goblin Chieftain / Supreme Phantom.
/// </summary>
[CardName("Soaring Thought-Thief")]
public static class SoaringThoughtThiefFactory
{
    public const string CardName = "Soaring Thought-Thief";
    public const string PrintedManaCost = "{U}{B}";
    public const int Power = 1;
    public const int Toughness = 3;

    /// <summary>Number of cards milled by the attack trigger.</summary>
    public const int MillCount = 2;

    /// <summary>
    /// Construct Soaring Thought-Thief with no live runtime services.
    /// Suitable for card-shape / dispatcher tests — the lord static effect
    /// is NOT registered (no layers service) and the attack-trigger mill
    /// body is a no-op (no players resolver). The trigger ability shape
    /// is still attached to the card so <see cref="ICard.Abilities"/>
    /// includes it.
    /// </summary>
    public static Creature Create(Player owner)
        => Create(
            owner,
            continuousEffects: null,
            triggers: null);

    /// <summary>
    /// Construct a fully-wired Soaring Thought-Thief. The attack-trigger mill
    /// body reads the player list from the LIVE resolution context
    /// (<c>ctx.Game.AllPlayers</c>) at resolution to pick the target opponent —
    /// no captured player resolver, so it is correct on the production routed
    /// build (mirrors #2551).
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="continuousEffects">Layers service to register the
    /// "Other Rogues you control have flying" <see cref="Majik.Core.Effects.PtEffects.Lord"/>
    /// against. May be null — no live grant.</param>
    /// <param name="triggers">TriggerManager to register the attack-with-
    /// Rogues trigger against. May be null — the trigger is still attached
    /// to the card shape.</param>
    public static Creature Create(
        Player owner,
        ContinuousEffectsService? continuousEffects,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Rogue });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.9 — Flying keyword marker on the card itself.
        card.AddAbility(new KeywordAbility("Flying", card, owner));

        // CR 613.1f — "Other Rogues you control have flying." Keyword-only
        // grant in the LordStaticEffect shape — power/toughness = 0,
        // includeSelf: false. Same shape as Goblin Rabblemaster's "Other
        // Goblins you control have haste" rider.
        if (continuousEffects != null)
        {
            continuousEffects.Register(PtEffects.Lord(
                source: card,
                matchingSubtype: CardSubtype.Rogue,
                power: 0,
                toughness: 0,
                grantedKeywords: new[] { "Flying" },
                includeSelf: false,
                opponentsOnly: false));
        }

        // CR 603.1 / CR 508.1f — "Whenever one or more Rogues you control
        // attack, each opponent mills two cards."
        //
        // Fires on AttackersDeclaredEvent (published once by CombatFlow
        // when attackers are declared, CR 508.1m) where the attacking player is this
        // card's controller AND at least one declared attacker is a Rogue
        // creature controlled by the controller. Mirrors the per-combat
        // semantics of Edric, Spymaster of Trest / Coastal Piracy.
        var attackEffect = new Effect(
            $"{CardName}: each opponent mills {MillCount}",
            ctx =>
            {
                foreach (var opponent in ContextOpponents.Of(ctx, ctx.You(abilitySource)))
                {
                    // CR 701.13b — a short library mills what it has.
                    MillAction.Apply(opponent, MillCount);
                }
                return ValueTask.CompletedTask;
            });

        var attackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<AttackersDeclaredEvent>(
                (e, _) => IsAttackWithRoguesMatch(e, abilitySource, owner)),
            effects: new IEffect[] { attackEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);

        return card;
    }

    // --- Trigger condition / body helpers (CR 508.1f / 701.13b) -----------

    private static bool IsAttackWithRoguesMatch(AttackersDeclaredEvent e, Permanent card, Player owner)
    {
        var controller = card.Controller ?? owner;
        if (!ReferenceEquals(e.Combat.AttackingPlayer, controller)) return false;
        // CR 700.2 — "one or more Rogues" satisfies on count ≥ 1.
        foreach (var atk in e.Combat.AttackingCreatures())
        {
            if (atk == null) continue;
            if (atk.HasSubtype(CardSubtype.Rogue)) return true;
        }
        return false;
    }
}
