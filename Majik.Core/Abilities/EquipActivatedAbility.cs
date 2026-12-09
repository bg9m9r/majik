using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Targeting;

namespace Majik.Core.Abilities;

/// <summary>
/// First-class primitive for Equipment's printed equip activated ability
/// (CR 702.6): "Equip {cost}: Attach to target creature you control.
/// Activate only as a sorcery."
///
/// <para>
/// Replaces the per-factory hand-rolled <see cref="ActivatedAbility"/>
/// + <see cref="Effect"/> wiring that every Equipment was duplicating.
/// Encapsulates four things in one shape:
/// </para>
///
/// <list type="number">
///   <item><description><b>Printed equip cost</b> (mana) — exposed via
///   <see cref="EquipCost"/>. Tests inspecting
///   <see cref="ActivatedAbility.Costs"/> still see a
///   <see cref="ManaCostCost"/>, preserving the legacy
///   <c>Costs.OfType&lt;ManaCostCost&gt;().Single()</c> shape assertions.</description></item>
///   <item><description><b>Dynamic cost provider</b> — a per-permanent
///   <see cref="CostProvider"/> delegate consulted at cost-pay time. Default
///   returns the printed <see cref="EquipCost"/>. What other permanents do to
///   an equip cost (<see cref="Costs.EquipCostModifiers"/>) applies to every
///   equip ability, whatever its provider.</description></item>
///   <item><description><b>Sorcery-speed gate</b> (CR 117.1a / 307.5) —
///   <see cref="ActivatedAbility.IsSorcerySpeed"/> = true. The
///   <see cref="Majik.Core.Rules.ActionValidator"/> enforces it.</description></item>
///   <item><description><b>Target-creature-you-control</b> shape (CR 702.6b)
///   — exposed via <see cref="TargetCreature"/>. Min/Max = 1; legal
///   candidates are scanned live from the activating player's battlefield
///   at agent-prompt time via the request's
///   target filter. v1 falls back to the
///   deterministic-first-creature picker when an agent doesn't supply
///   <see cref="ActivatedAbility.ChosenTargets"/> (so existing
///   <c>activated.Resolve()</c> shape-tests don't need refactoring).</description></item>
/// </list>
///
/// <para>
/// On resolution, the Equipment <see cref="ActivatedAbility.Source"/>
/// is attached (CR 701.3) to the chosen target via <see cref="Permanent.AttachTo"/>;
/// if it was already attached to a different creature, the move is automatic
/// (Permanent.AttachTo calls Unattach() first).
/// </para>
///
/// <para>
/// LTB-unattach (CR 704.5n) is handled elsewhere — when the equipped
/// creature leaves the battlefield, the existing zone-move pipeline drops
/// the AttachedTo edge. This primitive is purely about the activation flow.
/// </para>
/// </summary>
public sealed class EquipActivatedAbility : ActivatedAbility
{
    /// <summary>
    /// The printed equip cost (e.g. {2} on Sword of Fire and Ice).
    /// </summary>
    public ManaCost EquipCost { get; }

    /// <summary>
    /// The Equipment's own cost for this ability, before what other permanents
    /// do to it (<see cref="Costs.EquipCostModifiers"/>). Receives the
    /// equipment <see cref="Permanent"/> source and the target the cost is
    /// being priced for (null: none chosen). Defaults to
    /// <c>(_, _) =&gt; EquipCost</c>; an Equipment that discounts its own equip
    /// (Ghostfire Blade) supplies one.
    /// </summary>
    public Func<Permanent, Permanent?, ManaCost> CostProvider { get; }

    /// <summary>
    /// The "creature you control" target request (CR 702.6b). Exposed for
    /// agent-prompt pipelines; equivalent to the single entry in
    /// <see cref="ActivatedAbility.TargetRequests"/>.
    /// </summary>
    public TargetRequest TargetCreature { get; }

    private readonly Permanent _equipmentSource;
    private readonly Action<Permanent, Permanent>? _onAttached;

    /// <summary>
    /// Construct an Equip activated ability for <paramref name="source"/>
    /// with the printed cost <paramref name="cost"/>. The default
    /// <see cref="CostProvider"/> always returns the printed cost; pass
    /// <paramref name="costProvider"/> for a cost the Equipment itself changes.
    /// <paramref name="onAttached"/> fires after a successful attach
    /// (CR 701.3) and is used by cards like Sword of Feast and Famine to
    /// re-sync per-bearer lifecycles after a re-equip.
    /// <paramref name="attachRestriction"/> (CR 702.6e) narrows the legal
    /// attach targets — e.g. O-Naginata's "can be attached only to a creature
    /// with power 3 or greater". Null = no restriction (the default for the
    /// rest of the equipment cycle).
    /// </summary>
    public EquipActivatedAbility(
        Permanent source,
        ManaCost cost,
        Func<Permanent, Permanent?, ManaCost>? costProvider = null,
        Action<Permanent, Permanent>? onAttached = null,
        Func<Permanent, bool>? attachRestriction = null)
        : this(source, cost, costProvider, onAttached, attachRestriction, BuildTargetRequest(source, attachRestriction))
    {
    }

    /// <summary>String-cost convenience overload. Parses the cost via
    /// <see cref="ManaCost.Parse"/>.</summary>
    public EquipActivatedAbility(
        Permanent source,
        string cost,
        Func<Permanent, Permanent?, ManaCost>? costProvider = null,
        Action<Permanent, Permanent>? onAttached = null,
        Func<Permanent, bool>? attachRestriction = null)
        : this(source, ManaCost.Parse(cost ?? string.Empty), costProvider, onAttached, attachRestriction)
    {
    }

    private EquipActivatedAbility(
        Permanent source,
        ManaCost cost,
        Func<Permanent, Permanent?, ManaCost>? costProvider,
        Action<Permanent, Permanent>? onAttached,
        Func<Permanent, bool>? attachRestriction,
        TargetRequest targetRequest)
        : base(
            source: source ?? throw new ArgumentNullException(nameof(source)),
            controller: (source.Controller ?? source.Owner)
                ?? throw new ArgumentException("Equipment source must have a controller or owner", nameof(source)),
            costs: new ICost[] { new EquipManaCostCost(source, cost, costProvider) },
            effects: BuildEffects(source, onAttached, attachRestriction),
            targetRequests: new[] { targetRequest },
            sorcerySpeed: true)
    {
        _equipmentSource = source;
        _onAttached = onAttached;
        EquipCost = cost ?? throw new ArgumentNullException(nameof(cost));
        CostProvider = costProvider ?? ((_, _) => cost);
        TargetCreature = targetRequest;
    }

    private static TargetRequest BuildTargetRequest(
        Permanent source,
        Func<Permanent, bool>? attachRestriction)
    {
        var controller = source.Controller ?? source.Owner;
        return TargetRequest.For(
                TargetSpec.Matching(
                    "Attach to target creature you control",
                    attachRestriction,
                    static (view, restriction) =>
                    {
                        // CR 702.6b — creatures the Equipment's controller controls ("you" is
                        // the activating player, so a stolen Equipment equips its new
                        // controller's creatures).
                        var self = view.SourceCard as Permanent;
                        // CR 301.5c — an Equipment that is also a creature can't equip a creature.
                        if (self?.IsEffectivelyCreature() == true) return Array.Empty<object>();
                        // #4352 — a creature by its current types (CR 205.1b, 613.1d):
                        // a land animated into a creature can be equipped (CR 301.5c).
                        return view.Viewer.Zones.Battlefield.GetCards()
                            .Creatures()
                            .Where(c => ReferenceEquals(c.Controller, view.Viewer))
                            // CR 301.5c — an Equipment can't equip itself.
                            .Where(c => !ReferenceEquals(c, self))
                            .Where(c => restriction == null || restriction(c))
                            .Cast<object>()
                            .ToList();
                    }));
    }

    private static IEffect[] BuildEffects(
        Permanent source,
        Action<Permanent, Permanent>? onAttached,
        Func<Permanent, bool>? attachRestriction)
    {
        return new IEffect[]
        {
            new Effect(
                $"{source.Name}: equip — attach to target creature you control",
                () => AttachOnResolve(source, onAttached, attachRestriction))
        };
    }

    /// <summary>
    /// Resolution shape (CR 608) — attach <paramref name="source"/> to the
    /// chosen target if one was supplied; otherwise fall back to the
    /// deterministic-first-controller-creature picker that the legacy
    /// hand-rolled equip ability used (so shape-only tests that build an
    /// equipment and call <c>activated.Resolve()</c> without an agent loop
    /// still observe an attach).
    /// </summary>
    private static void AttachOnResolve(
        Permanent source,
        Action<Permanent, Permanent>? onAttached,
        Func<Permanent, bool>? attachRestriction)
    {
        var you = source.Controller ?? source.Owner;
        if (you == null) return;
        // CR 301.5c — an Equipment that became a creature (Karn's animation) can't equip a creature.
        if (source.IsEffectivelyCreature()) return;

        // Pull the chosen target from the most-recently-activated equip
        // ability hung off the source, if any. Effects don't have a
        // back-pointer to their owning ability, so the fallback path is
        // identical to the legacy factory shape.
        Permanent? bearer = null;

        foreach (var ability in source.Abilities)
        {
            if (ability is EquipActivatedAbility eq
                && ReferenceEquals(eq.Source, source)
                && eq.ChosenTargets.Count > 0
                && eq.ChosenTargets[0].Count > 0
                && eq.ChosenTargets[0][0] is Permanent chosen
                && chosen.Zone == Majik.Core.Zones.ZoneType.Battlefield
                && chosen.IsEffectivelyCreature()
                && !ReferenceEquals(chosen, source) // CR 301.5c — it can't equip itself
                && ReferenceEquals(chosen.Controller, you)
                // CR 702.6e / 608.2b — a chosen target that no longer meets
                // the equip restriction on resolution is illegal; reject it
                // so the attach is a no-op rather than an illegal attach.
                && (attachRestriction == null || attachRestriction(chosen)))
            {
                bearer = chosen;
                break;
            }
        }

        bearer ??= you.Zones.Battlefield.GetCards()
            .Creatures()
            .Where(c => ReferenceEquals(c.Controller, you) && !ReferenceEquals(c, source))
            // CR 702.6e — the deterministic-fallback picker must also honour
            // the equip restriction.
            .FirstOrDefault(c => attachRestriction == null || attachRestriction(c));

        if (bearer == null) return; // No legal target → no-op (CR 608.2b).
        source.AttachTo(bearer);
        onAttached?.Invoke(source, bearer);
    }

    /// <summary>
    /// Dynamic mana-cost cost shim — re-evaluates the effective cost via
    /// the <see cref="EquipActivatedAbility.CostProvider"/> on every
    /// <see cref="ManaCostCost.CostTargeting(Player?, IReadOnlyList{IReadOnlyList{object}})"/>. Surfaces as a normal
    /// <see cref="ManaCostCost"/> via the base type so existing shape
    /// assertions (<c>Costs.OfType&lt;ManaCostCost&gt;().Single().Cost.Generic</c>)
    /// continue to read the PRINTED cost — Puresteel's zero-cost rider is
    /// applied only at pay time, not at the printed-shape level.
    /// </summary>
    private sealed class EquipManaCostCost : ManaCostCost
    {
        private readonly Permanent _source;
        private readonly Func<Permanent, Permanent?, ManaCost>? _costProvider;

        public EquipManaCostCost(
            Permanent source,
            ManaCost printedCost,
            Func<Permanent, Permanent?, ManaCost>? costProvider)
            : base(printedCost)
        {
            _source = source;
            _costProvider = costProvider;
        }

        private ManaCost OwnCost(Permanent? target)
        {
            if (_costProvider == null) return Cost;
            try
            {
                return _costProvider(_source, target) ?? Cost;
            }
            catch
            {
                return Cost;
            }
        }

        public override bool ReadsTargets => true;

        /// <summary>CR 702.6, 601.2f — what the equip cost asks for now with no
        /// target chosen (nothing under Puresteel Paladin's metalcraft).</summary>
        public override ManaCost CostFor(Player? player) => CostTargeting(player, []);

        public override ManaCost CostTargeting(Player? player, IReadOnlyList<IReadOnlyList<object>> targets)
        {
            var target = targets is [[Permanent chosen, ..], ..] ? chosen : null;
            return EquipCostModifiers.Apply(_source, target, OwnCost(target));
        }
    }
}
