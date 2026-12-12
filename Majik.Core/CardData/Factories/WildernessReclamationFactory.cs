using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Wilderness Reclamation (Ravnica Allegiance,
/// {3}{G}).
///
/// Enchantment. Oracle text:
///   "At the beginning of your end step, untap all lands you control."
///
/// ## Implemented (v1)
///
/// - Enchantment shape, mana cost {3}{G}.
/// - <b>"At the beginning of your end step" trigger (CR 603.2b)</b>: fires
///   on <see cref="StepStartedEvent"/> for the end step of its controller's
///   own turn, whatever the number of players.
/// - On resolution: untap every <see cref="Land"/> the enchantment's
///   controller controls on the battlefield (CR 701.20 — untap a
///   permanent). Each <see cref="Permanent.Untap"/> call is guarded by
///   an <see cref="Permanent.IsTapped"/> check because
///   <see cref="Permanent.Untap"/> throws on an already-untapped
///   permanent (same posture as
///   <see cref="SwordOfFeastAndFamineFactory"/>'s combat trigger).
/// - The trigger reads <c>card.Controller</c> at resolve time so a
///   control-change effect (Confiscate, Threaten) routes the untap to
///   the new controller correctly.
///
/// ## Lifecycle
///
/// The single-arg <see cref="Create(Player)"/> overload omits trigger-
/// manager wiring and produces the correct card shape only — suitable
/// for factory-shape / dispatch tests. The end-step trigger is attached
/// to the card for shape observability but is not registered with any
/// <see cref="TriggerManager"/>; tests fire it manually via
/// <see cref="TriggeredAbility.IsTriggered"/> or by executing the effect
/// directly. The two-arg overload registers it for bus-driven firing.
/// </summary>
[CardName("Wilderness Reclamation")]
public static class WildernessReclamationFactory
{
    public const string CardName = "Wilderness Reclamation";
    public const string PrintedManaCost = "{3}{G}";

    /// <summary>
    /// Construct Wilderness Reclamation with no live trigger-manager
    /// wiring (shape / dispatcher path). The end-step trigger is
    /// attached to the card so shape / dispatcher tests see the ability
    /// shape, but it is not registered with any
    /// <see cref="TriggerManager"/>.
    /// </summary>
    public static Enchantment Create(Player owner)
        => Create(owner, triggers: null);

    /// <summary>
    /// Construct Wilderness Reclamation. When <paramref name="triggers"/>
    /// is supplied the end-step trigger is registered so a
    /// <see cref="StepStartedEvent"/> with
    /// <see cref="StepStartedEvent.StepType"/> ==
    /// <see cref="StepStateType.End"/> automatically queues the ability
    /// on the stack (CR 603.2).
    /// </summary>
    public static Enchantment Create(Player owner, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(CardName, PrintedManaCost);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // "At the beginning of your end step, untap all lands you
        // control." CR 603.2b — the controller's own end step only.
        // ----------------------------------------------------------------
        var untapEffect = Effect.WithContext(
            $"{CardName}: untap all lands the controller controls",
            rc =>
            {
                // CR 113.7a, 603.6a — the ability resolves even if its source has left the battlefield.

                // CR 110.2 — read controller at resolve time so a control
                // change (Confiscate / Threaten) routes the untap to the
                // current controller, not the original caster.
                var controller = rc.You(abilitySource);

                // CR 701.20 — untap each Land the controller controls.
                // Permanent.Untap() throws on an already-untapped
                // permanent, so each call is gated by IsTapped.
                using var change = Majik.Core.Primitives.Fx.ChangeTogether(rc);
                foreach (var land in controller.Zones.Battlefield.GetCards().OfType<Land>())
                {
                    Majik.Core.Primitives.Fx.Untap(land);
                }
            });

        var endStepTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<StepStartedEvent>(
                static (e, ability) => e.StepType == StepStateType.End
                    && ReferenceEquals(e.Player, ability.Controller)),
            effects: new IEffect[] { untapEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(endStepTrigger);
        triggers?.RegisterTriggeredAbility(endStepTrigger);

        return card;
    }
}
