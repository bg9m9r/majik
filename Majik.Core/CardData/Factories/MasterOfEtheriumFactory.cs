using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Master of Etherium (Shards of Alara, {2}{U}).
///
/// Artifact Creature — Vedalken Wizard. Oracle text (per Modern seed):
///   "Master of Etherium's power and toughness are each equal to the
///    number of artifacts you control.
///    Other artifact creatures you control get +1/+1."
///
/// ## Implemented (v1)
///
/// - <b>Artifact Creature — Vedalken Wizard</b> at <c>{2}{U}</c>. The base
///   <see cref="Creature"/> ctor only registers
///   <see cref="CardType.Creature"/>; the Artifact type is additively
///   stamped via <c>AddCardType(CardType.Artifact)</c> (mirrors
///   <see cref="SteelOverseerFactory"/> / <see cref="KappaCannoneerFactory"/>'s
///   multi-type shape). Master of Etherium counts as one of its own
///   artifacts for the CDA's "number of artifacts you control" tally
///   (the master is an artifact you control), but it does NOT count for
///   its own +1/+1 anthem (the anthem says "Other artifact creatures").
/// - <b>CDA P/T (CR 604.3 / 613.2 — Layer 7a)</b>: power and toughness
///   each equal the count of artifacts controlled by Master of Etherium's
///   controller. Wired via <see cref="CharacteristicPowerToughness"/> whose
///   evaluators read the controller's battlefield artifacts live at
///   compute time (mirrors <see cref="MortivoreFactory"/>'s graveyard
///   scan). Printed P/T is */* (CR 208.2c); we seed
///   <c>BasePower=0, BaseToughness=0</c> as harmless placeholders since
///   Layer 7a overwrites them on every
///   <see cref="ContinuousEffectsService.Compute(Permanent)"/>.
/// - <b>Lord static (CR 613.7c — Layer 7c)</b>: "Other artifact creatures
///   you control get +1/+1." Implemented via a tailored
///   <see cref="MasterOfEtheriumLordEffect"/> (private nested) that
///   filters on Artifact + Creature card types AND
///   <c>controller == source.Controller</c> AND <c>!ReferenceEquals(self,
///   source)</c>. The existing <see cref="Majik.Core.Effects.PtEffects.Lord"/> is keyed on
///   a single <see cref="CardSubtype"/> (Merfolk / Spirit / Goblin /
///   etc.) — Master of Etherium needs a card-TYPE filter, so a tailored
///   variant is shipped here.
///
/// ## Lifecycle
///
/// ETB/LTB lifecycle of the lord effect: subscribe to
/// <see cref="CardMovedEvent"/>; register it when Master of Etherium enters
/// the battlefield, unregister when it leaves. The
/// <see cref="MasterOfEtheriumLordEffect.IsActive"/> battlefield gate is a
/// belt-and-braces redundancy if no event bus is supplied.
///
/// ## Wiring overloads
///
/// - <see cref="Create(Player)"/> — shape only. No CDA, no anthem; the
///   card is structurally correct (name, types, P/T placeholders) but
///   the layer-7 effects don't register without a continuous-effects
///   service. Suitable for dispatcher / shape tests.
/// - <see cref="Create(Player, ContinuousEffectsService, IEventBus?)"/>
///   — fully wired. CDA + lord register on ETB and unregister on LTB.
///
/// ## Deferred (v1 gaps)
///
/// - <b>"Artifacts you control" count semantics</b>: the count includes
///   token artifacts and the master itself (the printed wording covers
///   every artifact-typed permanent the controller controls). The
///   tally reads <c>Battlefield.GetCards()</c> for cards with
///   <see cref="CardType.Artifact"/> at compute time.
/// </summary>
[CardName("Master of Etherium")]
public static class MasterOfEtheriumFactory
{
    public const string CardName = "Master of Etherium";
    public const string PrintedManaCost = "{2}{U}";

    /// <summary>Build the card with its characteristic-defining ability; the
    /// artifact-creature anthem needs the game's layers.</summary>
    public static Creature Create(Player owner)
        => Create(owner, effects: null);

    /// <summary>
    /// The dispatcher's effects-aware shape: <see cref="MasterOfEtheriumLordEffect"/>
    /// (layer 7c, "Other artifact creatures you control get +1/+1") is registered
    /// while the card is on the battlefield.
    /// </summary>
    public static Creature Create(Player owner, ContinuousEffectsService? effects)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T is */* (CR 208.2a); the ability below defines it.
        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: 0,
            toughness: 0,
            subtypes: new[] { CardSubtype.Vedalken, CardSubtype.Wizard });

        // CR 301.1 / 302.1 — Master of Etherium is an Artifact Creature.
        // Stamp Artifact on the Creature shell so HasType lookups see it
        // (mirrors Steel Overseer / Kappa Cannoneer). The master then
        // counts as one of its own artifacts for the CDA tally — matches
        // the printed wording ("the number of artifacts you control"
        // includes the master itself).
        card.AddCardType(CardType.Artifact);

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(
            ctx => ctx.PermanentsYouControl(CardType.Artifact).Count()));

        if (effects != null)
        {
            new EtheriumLifecycle(card, effects, effects.EventBus).Attach();
        }

        return card;
    }

    /// <summary>
    /// Count artifacts controlled by <paramref name="controller"/> on the
    /// battlefield (CR 109.5 — "you control" reads each card's current
    /// controller). Includes token artifacts and the master itself.
    /// Pure helper exposed for tests.
    /// </summary>
    public static int CountArtifactsControlled(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        var count = 0;
        foreach (var c in controller.Zones.Battlefield.GetCards())
        {
            if (c.HasType(CardType.Artifact)) count++;
        }
        return count;
    }

    /// <summary>
    /// ETB/LTB lifecycle binder for Master of Etherium. Subscribes to
    /// <see cref="CardMovedEvent"/>; registers the anthem when the master
    /// enters the battlefield and unregisters it when it leaves.
    /// </summary>
    private sealed class EtheriumLifecycle
    {
        private readonly Permanent _source;
        private readonly ContinuousEffectsService _effects;
        private readonly IEventBus? _eventBus;
        private readonly Action<CardMovedEvent> _handler;
        private MasterOfEtheriumLordEffect? _lord;
        private bool _attached;

        public EtheriumLifecycle(
            Permanent source,
            ContinuousEffectsService effects,
            IEventBus? eventBus)
        {
            _source = source;
            _effects = effects;
            _eventBus = eventBus;
            _handler = OnEvent;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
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
            var shouldBeActive = _source.Zone == ZoneType.Battlefield;
            if (shouldBeActive && _lord == null)
            {
                _lord = new MasterOfEtheriumLordEffect(_source);
                _effects.Register(_lord);
            }
            else if (!shouldBeActive && _lord != null)
            {
                _effects.Unregister(_lord);
                _lord = null;
            }
        }
    }
}

/// <summary>
/// Master of Etherium's "Other artifact creatures you control get +1/+1"
/// static (CR 613.7c — Layer 7c).
///
/// The existing <see cref="Majik.Core.Effects.PtEffects.Lord"/> filters on a single
/// <see cref="CardSubtype"/>, which doesn't fit Master of Etherium's
/// type-level filter (Artifact + Creature card types, not a creature
/// subtype). A tailored variant is shipped here.
///
/// Filter:
///   - Target is on the battlefield (CR 613.7c — continuous effects
///     apply only to permanents).
///   - Target is NOT the master itself (CR 109.5 — "Other ...").
///   - Target's controller is the master's controller (CR 109.5 — "you
///     control").
///   - Target has both <see cref="CardType.Creature"/> and
///     <see cref="CardType.Artifact"/>.
/// </summary>
public sealed class MasterOfEtheriumLordEffect : StaticAbilityEffect
{
    private readonly Permanent _source;

    public MasterOfEtheriumLordEffect(Permanent source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public override Layer Layer => Layer.PT_Modify;

    /// <summary>CR 613.1g — the lord permanent generating this effect.</summary>
    public override Permanent? Source => _source;

    public override bool IsActive() => _source.Zone == ZoneType.Battlefield;

    public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);

    // #4056: a crewed Vehicle is a creature without being the Creature class.
    public override bool AppliesTo(Permanent creature)
    {
        if (creature.Zone != ZoneType.Battlefield) return false;
        if (!IsCreatureForLaterLayer(creature)) return false;
        // CR 109.5 — "Other" excludes the source itself.
        if (ReferenceEquals(creature, _source)) return false;
        // CR 109.5 — "you control" matches the source's controller.
        if (!ReferenceEquals(creature.Controller, _source.Controller)) return false;
        // Type filter: Artifact + Creature. Creature is implied by the
        // Creature-typed receiver; we still gate on Artifact explicitly.
        return creature.HasType(CardType.Artifact);
    }

    public override void Apply(CreatureCharacteristics chars)
    {
        chars.Power += 1;
        chars.Toughness += 1;
    }

    /// <summary>
    /// Sim-only: reconstruct an identical <see cref="MasterOfEtheriumLordEffect"/>
    /// bound to <paramref name="clonedSource"/> for the search-sandbox clone.
    /// All filtering reads clonedSource.Controller live (correctly remapped).
    /// preserves: nothing scalar; source → clonedSource.
    /// </summary>
    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        => new MasterOfEtheriumLordEffect(clonedSource);
}
