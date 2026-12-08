using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.Core.Primitives;

using Majik.Core.Costs;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Puresteel Paladin (New Phyrexia, {1}{W}).
///
/// Creature — Human Knight 2/2. Oracle text:
///   "Whenever an Equipment enters under your control, you may draw a card.
///    As long as you control three or more artifacts, Equipment you control
///    have equip {0}."
///
/// ## Implemented (v1)
///
/// - 2/2 Human Knight with mana cost {1}{W}.
/// - <b>ETB-draw trigger (CR 603.1)</b>: a <see cref="TriggeredAbility"/> over
///   <see cref="CardMovedEvent"/> matches when any <see cref="CardType.Artifact"/>
///   carrying the <see cref="CardSubtype.Equipment"/> subtype enters the
///   battlefield AND its controller is Puresteel's controller. Effect:
///   draw a card (top of controller's library → hand). The trigger fires
///   for the controller's own Equipment plays as well as for any other
///   move that lands an Equipment under their control (e.g. Stoneforge
///   Mystic's activated ability puts an Equipment from hand onto the
///   battlefield — the trigger sees that move and offers the draw).
///   The printed wording is "you may", which v1 models as an unconditional
///   draw at the resolution step; the "may" gate would normally be a
///   controller agent prompt — same simplification as Up the Beanstalk's
///   ETB draw (a forced draw is strictly stronger so this is observationally
///   correct against any rational agent).
/// - <b>Zero-equip static (CR 604.2, 702.6)</b>: a
///   <see cref="ZeroEquipCostAbility"/> on the card. The shared equip cost
///   provider (<see cref="ZeroEquipCostProvider"/>, the default
///   <c>costProvider</c> of every Equipment factory's Equip ability) reads it
///   from the controller's battlefield as the cost is determined: artifacts
///   only count (Puresteel itself is not one), opponents' do not.
///
/// ## Deferred (v1 gaps)
///
/// - <b>"You may" prompt</b>: the ETB-draw effect is unconditional. A
///   future agent prompt should gate the draw behind controller consent.
/// </summary>
[CardName("Puresteel Paladin")]
public static class PuresteelPaladinFactory
{
    public const string CardName = "Puresteel Paladin";
    public const string Cost = "{W}{W}";

    /// <summary>
    /// Cost-provider hook for <see cref="EquipActivatedAbility"/>: the shared
    /// equip-cost-modification seam consulted at activation / pay time. Layers
    /// two static cost effects (CR 117.7 / 702.6c) over the printed equip cost:
    ///
    /// <list type="number">
    ///   <item><description><b>Zero-equip override</b> — while a permanent the
    ///   equipment's controller controls has an active
    ///   <see cref="ZeroEquipCostAbility"/>, the cost is
    ///   <see cref="ManaCost.Zero"/> ("Equipment you control have equip
    ///   {0}").</description></item>
    ///   <item><description><b>Per-target reduction</b> — otherwise the chosen
    ///   target's <see cref="EquipCostReductionAbility"/> reductions (Fervent
    ///   Champion) are subtracted from the printed <i>generic</i> portion
    ///   (CR 118.7a: coloured pips untouched, floor at zero).</description></item>
    /// </list>
    ///
    /// <para>
    /// Wired as the default <c>costProvider</c> on every retrofitted
    /// equipment factory; live game state alone gates whether either effect
    /// applies, so unequipped / Puresteel-less / Fervent-less boards see the
    /// printed cost.
    /// </para>
    /// </summary>
    public static Majik.Core.ValueObjects.ManaCost ZeroEquipCostProvider(Permanent source)
    {
        var ctrl = source.Controller ?? source.Owner;
        var equip = source.Abilities
            .OfType<EquipActivatedAbility>()
            .FirstOrDefault();
        var printed = equip?.EquipCost
            ?? Majik.Core.ValueObjects.ManaCost.Zero;

        // (1) Puresteel-style zero override takes precedence — equip {0}.
        if (ctrl != null && ZeroEquipCostAbility.ActiveFor(ctrl))
            return Majik.Core.ValueObjects.ManaCost.Zero;

        // (2) Fervent-Champion-style per-target reduction (CR 117.7). The
        // reduction is keyed on the creature the equip ability targets, so we
        // read the chosen target off the equip ability hung on the source. No
        // chosen target (shape-only path / deterministic picker) → no
        // reduction (the registry can't know which creature is being equipped
        // until a target is chosen).
        var reduction = ctrl != null ? ChosenTargetReduction(equip, ctrl) : 0;
        if (reduction <= 0) return printed;

        var newGeneric = Math.Max(0, printed.Generic - reduction);
        return printed.WithGeneric(newGeneric);
    }

    /// <summary>
    /// The <see cref="EquipCostReductionAbility"/> reductions of the creature
    /// the equip ability currently targets; 0 while it has no target.
    /// </summary>
    private static int ChosenTargetReduction(EquipActivatedAbility? equip, Player activator)
    {
        if (equip == null) return 0;
        if (equip.ChosenTargets.Count == 0) return 0;
        if (equip.ChosenTargets[0].Count == 0) return 0;
        if (equip.ChosenTargets[0][0] is not Permanent target) return 0;
        return EquipCostReductionAbility.For(target, activator);
    }

    /// <summary>
    /// Construct Puresteel Paladin with no live trigger-manager wiring: the
    /// ETB-draw trigger and the zero-equip static are on the card.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    /// <summary>
    /// Construct Puresteel Paladin with optional runtime services.
    /// When <paramref name="triggers"/> is supplied, the ETB-draw trigger
    /// is registered with the manager.
    /// </summary>
    public static Creature Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: Cost,
            power: 2,
            toughness: 2,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Knight });

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Triggered ability — "Whenever an Equipment enters under your
        // control, you may draw a card." (CR 603.1)
        // ----------------------------------------------------------------
        var equipmentEtbCondition = new EventTriggerCondition<CardMovedEvent>((e, _) =>
            e.ToZone == ZoneType.Battlefield
            && e.Card.HasType(CardType.Artifact)
            && e.Card.HasSubtype(CardSubtype.Equipment)
            && ReferenceEquals(e.Card.Controller, owner));

        var drawEffect = new Effect(
            "Puresteel Paladin — may draw a card when an Equipment enters under your control",
            () =>
            {
                // v1: forced draw (no agent prompt — see class xmldoc).
                // Mirrors UpTheBeanstalkFactory.DrawOne.
                var top = owner.Zones.Library.GetCards().FirstOrDefault();
                if (top == null) return;
                Fx.CompleteDraw(owner, top);
            });

        var drawTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: equipmentEtbCondition,
            effects: new IEffect[] { drawEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(drawTrigger);
        triggers?.RegisterTriggeredAbility(drawTrigger);

        // Static ability — "As long as you control three or more artifacts,
        // Equipment you control have equip {0}." (CR 604.2, 702.6), read by
        // the shared equip cost provider above.
        card.AddAbility(new ZeroEquipCostAbility(artifactsNeeded: 3));

        return card;
    }
}
