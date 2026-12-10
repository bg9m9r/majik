using Majik.Core.CardData;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Dragon's Rage Channeler (Modern Horizons 2, {R}).
///
/// Creature — Human Shaman 1/1. Oracle text:
///   "Whenever you cast a noncreature spell, surveil 1.
///    Delirium — Dragon's Rage Channeler gets +2/+2 and has flying as long
///    as there are four or more card types among cards in your graveyard."
///
/// ## Implementation
///
/// - 1/1 Human Shaman with mana cost {R}.
///
/// - <b>Noncreature-cast surveil trigger (CR 603.1)</b>: a
///   <see cref="TriggeredAbility"/> over <see cref="SpellCastEvent"/> matches
///   when the spell's controller is Dragon's Rage Channeler's controller AND
///   the spell's card does NOT have <see cref="CardType.Creature"/>. Effect:
///   surveil 1 (CR 701.42) — peek the top card, route the decision through
///   the controller's <see cref="IPlayerAgent.ChooseSurveilDecisionAsync"/>
///   when registered, fall back to all-to-graveyard otherwise. Same agent /
///   fall-back pattern as <see cref="LedgerShredderFactory"/> and
///   <see cref="LibrarySurveyorFactory"/>. DRC's own cast (a creature spell)
///   does NOT trigger this — the noncreature predicate filters it out.
///
/// - <b>Delirium conditional static (CR 702.105 / 613.1f)</b>: a
///   <see cref="DeliriumPumpEffect"/> registered with the
///   <see cref="ContinuousEffectsService"/> when the runtime overload is
///   used. The effect is active iff DRC is on the battlefield AND the
///   controller's graveyard has 4+ distinct
///   <see cref="CardType"/> values (sampled via
///   <see cref="TarmogoyfFactory.CountDistinctCardTypes"/> on every
///   <see cref="ContinuousEffectsService.Compute(Permanent)"/>, so changes
///   to the graveyard reflect immediately — no event subscriptions). When
///   active, the effect adds +2/+2 in Layer 7c and grants the "Flying"
///   keyword in Layer 6 (one registered effect per layer — see
///   <see cref="DeliriumPumpEffect"/>).
///
/// ## Wiring overloads
///
/// - <see cref="Create(Player)"/> — card shape only. The surveil trigger
///   is attached for ability-shape observability but no TriggerManager is
///   registered; the delirium static is not wired to a
///   <see cref="ContinuousEffectsService"/>. Suitable for dispatcher /
///   structural tests.
/// - <see cref="Create(Player, IEventBus?, TriggerManager?, ContinuousEffectsService?)"/>
///   — fully-wired. When a trigger manager is supplied, the surveil
///   trigger fires from the bus. When a continuous-effects service is
///   supplied, the +2/+2 pump and Flying grant register / unregister via
///   a battlefield-zone lifecycle handler subscribed to the bus
///   (mirrors <see cref="TarmogoyfFactory"/>'s lifecycle wiring).
/// </summary>
[CardName("Dragon's Rage Channeler")]
public static class DragonsRageChannelerFactory
{
    public const string CardName = "Dragon's Rage Channeler";
    public const string Cost = "{R}";
    public const int DeliriumThreshold = 4;

    /// <summary>JSON slug for the embedded card definition (base shape +
    /// declarative noncreature-cast surveil trigger).</summary>
    public const string Slug = "dragons-rage-channeler";

    private static readonly Majik.Core.CardData.Definitions.CardDefinition Definition =
        Majik.Core.CardData.Definitions.CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>#3654 stage 1 — the deck-build entry point: wired against
    /// the game's live services.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var s = ctx.Services;
        var card = Create(ctx.Owner, s.EventBus, s.Triggers, effects: null);
        Permanent source = card;
        card.ActiveEffects = s.Effects;
        // CR 702.105 / 611.3a — the delirium static (+2/+2, flying) applies
        // only while DRC is on the battlefield, for its current controller.
        ctx.WhileOnBattlefield(card, () =>
        {
            var controller = CardBuildContext.ControllerOf(source);
            var pump = new DeliriumPumpEffect(source, controller, Layer.PT_Modify);
            var flying = new DeliriumPumpEffect(source, controller, Layer.Abilities);
            s.Effects.Register(pump);
            s.Effects.Register(flying);
            return () => { s.Effects.Unregister(pump); s.Effects.Unregister(flying); };
        });
        return card;
    }

    /// <summary>
    /// Construct Dragon's Rage Channeler with no live wiring. The
    /// surveil trigger is attached to the card for shape observability;
    /// the delirium static is not registered with a continuous-effects
    /// service. Suitable for dispatcher / shape tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null, effects: null);

    /// <summary>
    /// Construct Dragon's Rage Channeler with optional runtime services.
    /// </summary>
    internal static Creature Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers,
        ContinuousEffectsService? effects)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var built = CardDefinitionFactory.Build(Definition, owner);
        if (built is not Creature card)
        {
            throw new InvalidOperationException(
                $"Expected '{CardName}' to materialise as a Creature but got "
                + $"'{built.GetType().Name}'.");
        }

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Trigger — "Whenever you cast a noncreature spell, surveil 1."
        // CR 603.1 + CR 701.42. Now declarative: the JSON definition
        // (dragons-rage-channeler.json) carries a whenever_you_cast_spell
        // trigger with noncreatureOnly = true (spell controller is DRC's
        // controller AND the spell's card is not a Creature) wired to the
        // existing surveil_self effect (surveil 1 — agent-driven with the
        // all-to-graveyard fallback, byte-identical to the prior
        // hand-rolled effect). Register the JSON-built trigger(s) with the
        // supplied TriggerManager so the bus surfaces them as pending.
        // ----------------------------------------------------------------
        if (triggers != null)
        {
            foreach (var trigger in card.Abilities.OfType<TriggeredAbility>())
            {
                triggers.RegisterTriggeredAbility(trigger);
            }
        }

        // ----------------------------------------------------------------
        // Delirium static — "DRC gets +2/+2 and has flying as long as
        // there are four or more card types among cards in your
        // graveyard." (CR 702.105 / CR 613.1f). Two continuous effects
        // register together — one Layer 7c (+2/+2) and one Layer 6
        // (Flying grant). Both gate IsActive() on DRC being on the
        // battlefield AND delirium being satisfied (sampled live from
        // controller's graveyard on every Compute).
        //
        // When no ContinuousEffectsService is supplied (shape-only
        // path), the effects aren't registered — card shape still
        // reflects the printed 1/1 with the trigger attached.
        // ----------------------------------------------------------------
        if (effects != null)
        {
            var lifecycle = new DeliriumLifecycle(card, owner, effects, eventBus);
            lifecycle.Attach();
        }

        return card;
    }

    /// <summary>
    /// Sample the controller's graveyard for delirium (CR 702.105):
    /// true iff there are 4+ distinct <see cref="CardType"/> values
    /// across cards in <paramref name="controller"/>'s graveyard.
    /// Reuses <see cref="TarmogoyfFactory.CountDistinctCardTypes"/>.
    /// </summary>
    public static bool IsDeliriumActive(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return TarmogoyfFactory.CountDistinctCardTypes(
            controller.Zones.Graveyard.GetCards()) >= DeliriumThreshold;
    }

    /// <summary>
    /// CR 613.1f — continuous effect that pumps DRC's P/T by +2/+2
    /// (Layer 7c) OR grants the Flying keyword (Layer 6), gated on
    /// delirium (CR 702.105). One instance per layer is registered by
    /// <see cref="DeliriumLifecycle"/>.
    /// </summary>
    private sealed class DeliriumPumpEffect : StaticAbilityEffect
    {
        private readonly Permanent _source;
        private readonly Player _controller;
        private readonly Layer _layer;

        public DeliriumPumpEffect(Permanent source, Player controller, Layer layer)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _layer = layer;
        }

        public override Layer Layer => _layer;

        public override Permanent? Source => _source;

        public override bool IsActive() =>
            _source.Zone == Majik.Core.Zones.ZoneType.Battlefield
            && IsDeliriumActive(_controller);

        public override bool AppliesTo(Creature c) => AppliesTo((Permanent)c);

        public override bool AppliesTo(Permanent c) => ReferenceEquals(c, _source);

        public override void Apply(CreatureCharacteristics chars)
        {
            if (_layer == Layer.PT_Modify)
            {
                chars.Power += 2;
                chars.Toughness += 2;
            }
            else if (_layer == Layer.Abilities)
            {
                chars.Keywords.Add("Flying");
            }
        }

        /// <summary>
        /// Sim-only: reconstruct an identical <see cref="DeliriumPumpEffect"/> bound to
        /// <paramref name="clonedSource"/> for the search-sandbox clone.
        /// The controller is captured as a field; the cloned controller is obtained from
        /// clonedSource.Controller (remapped by RelinkReferences). Both the PT_Modify and
        /// Abilities layer instances are reconstructed independently by the cloner (one
        /// CloneForSim call per registered effect instance).
        /// preserves: _layer; source → clonedSource; controller → clonedSource.Controller.
        /// </summary>
        internal override ContinuousEffect? CloneForSim(
            Majik.Core.Cards.Permanent clonedSource,
            System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        {
            var clonedController = clonedSource.Controller;
            if (clonedController == null) return null;
            return new DeliriumPumpEffect(clonedSource, clonedController, _layer);
        }
    }

    /// <summary>
    /// ETB/LTB lifecycle binder for DRC's delirium static. Registers
    /// the +2/+2 (Layer 7c) and Flying (Layer 6) effects when DRC enters
    /// the battlefield; unregisters when it leaves. Mirrors
    /// <see cref="TarmogoyfFactory"/>'s lifecycle shape.
    /// </summary>
    private sealed class DeliriumLifecycle
    {
        private readonly Permanent _source;
        private readonly Player _controller;
        private readonly ContinuousEffectsService _effects;
        private readonly IEventBus? _eventBus;
        private readonly Action<CardMovedEvent> _handler;
        private DeliriumPumpEffect? _pumpRegistered;
        private DeliriumPumpEffect? _flyingRegistered;
        private bool _attached;

        public DeliriumLifecycle(
            Permanent source,
            Player controller,
            ContinuousEffectsService effects,
            IEventBus? eventBus)
        {
            _source = source;
            _controller = controller;
            _effects = effects;
            _eventBus = eventBus;
            _handler = OnEvent;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            _source.ActiveEffects = _effects;
            _eventBus?.Subscribe(_handler);
            Sync();
        }

        private void OnEvent(CardMovedEvent e)
        {
            var moved = e;
            if (!ReferenceEquals(moved.Card, _source)) return;
            Sync();
        }

        private void Sync()
        {
            var shouldBeActive = _source.Zone == Majik.Core.Zones.ZoneType.Battlefield;
            if (shouldBeActive && _pumpRegistered == null)
            {
                _pumpRegistered = new DeliriumPumpEffect(_source, _controller, Layer.PT_Modify);
                _flyingRegistered = new DeliriumPumpEffect(_source, _controller, Layer.Abilities);
                _effects.Register(_pumpRegistered);
                _effects.Register(_flyingRegistered);
            }
            else if (!shouldBeActive && _pumpRegistered != null)
            {
                _effects.Unregister(_pumpRegistered);
                if (_flyingRegistered != null) _effects.Unregister(_flyingRegistered);
                _pumpRegistered = null;
                _flyingRegistered = null;
            }
        }
    }
}
