using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.51 — Convoke. "Your creatures can help cast this spell. Each
/// creature you tap while casting this spell pays for {1} or one mana of
/// that creature's color."
///
/// <para>Convoke is the creature analogue of <see cref="ImproviseAdditionalCost"/>
/// (CR 702.126 — artifacts). It is technically a cost-modifier rather than a
/// true alternative cost: the caster announces the spell at its printed mana
/// cost, then for each untapped creature they control that they choose to tap
/// during cost payment, the cost is reduced by either {1} (one generic pip)
/// OR by one pip matching ANY colour of that creature (CR 702.51b — the
/// per-tap colour-vs-generic choice is the caster's, made independently per
/// tapped creature).</para>
///
/// <para><b>Modeled as an <see cref="IAdditionalCost"/>:</b> the caller (a
/// player agent, a bot probe, or a test) pre-selects untapped creatures the
/// caster controls and hands the resulting <see cref="ConvokeAdditionalCost"/>
/// to <see cref="Majik.Core.Game.SpellCastFlow.CastAsync"/> via the
/// <c>additionalCosts</c> list. The cast flow's CR 601.2f additional-cost
/// loop calls <see cref="CanPay"/> then <see cref="Pay"/>; <see cref="Pay"/>
/// taps the selected creatures, and the cast-flow's mana-cost computation
/// calls <see cref="ApplyTo"/> to reduce both coloured and generic pips
/// before prompting the agent for the remaining mana payment.</para>
///
/// <para>Mirror of <see cref="ImproviseAdditionalCost"/>'s shape. Difference:
/// Improvise reduces only GENERIC pips per CR 702.126; Convoke reduces
/// generic OR a coloured pip matching any of the creature's colours
/// per CR 702.51. The reduction strategy implemented here is the same one
/// pinned by <see cref="ConvokeAlternativeCost.ReduceCost"/>: greedy generic
/// first, then peel coloured pips in WUBRG order constrained to the
/// creature's colours. This is deterministic and well-defined; richer
/// per-tap policy (preserving specific coloured pips) is a follow-up.</para>
///
/// <para>The legacy <see cref="ConvokeAlternativeCost"/> remains as a thin
/// IAlternativeCost discovery shim that wraps an underlying
/// <see cref="ConvokeAdditionalCost"/>, mirroring
/// <see cref="Majik.Core.Players.Agents.ImproviseAlternativeCost"/>. The cast
/// flow consumes Convoke through the additional-cost rail only — the
/// alt-cost shim exists for the bot's probe surface.</para>
///
/// <para>CR rule references: 702.51 (Convoke), 702.126 (Improvise analogue),
/// 605.1 (mana abilities resolve first), 117.7c (cost-reduction floor),
/// 601.2f (additional-cost timing).</para>
/// </summary>
public sealed class ConvokeAdditionalCost : IPaysPartOfTotal
{
    /// <summary>The spell being cast with convoke.</summary>
    public ICard Source { get; }

    /// <summary>
    /// The creatures the caster has selected to tap as Convoke
    /// contributions. Each contributes one pip of cost reduction
    /// (CR 702.51 — {1} generic OR one coloured pip matching the
    /// creature's colour). Order is preserved for diagnostics + future
    /// downstream effects that count "creatures tapped for convoke".
    /// </summary>
    public IReadOnlyList<Permanent> Chosen { get; }

    /// <summary>
    /// Total pip reduction granted by tapping the chosen creatures —
    /// equal to <c>Chosen.Count</c>. Always non-negative.
    /// </summary>
    public int ReductionAmount => Chosen.Count;

    public IReadOnlyList<ICard> PaidWith => Chosen;

    /// <summary>CR 702.51a — each tapped creature pays for {1} or one mana of its colour.</summary>
    public ManaCost PayPartOf(ManaCost total) => ApplyTo(total);

    public string Description =>
        Chosen.Count == 0
            ? "Convoke"
            : $"Convoke — tap {Chosen.Count} creature(s)";

    public ConvokeAdditionalCost(ICard source, IReadOnlyList<Permanent> chosen)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        if (chosen == null) throw new ArgumentNullException(nameof(chosen));
        // Defensive copy — value object semantics; mirrors ImproviseAdditionalCost.
        Chosen = chosen.ToList();
    }

    /// <summary>
    /// CR 702.51a — legality check. Each chosen creature must be on the
    /// battlefield, controlled by the caster, untapped, and of card type
    /// <see cref="CardType.Creature"/>. Duplicates are rejected (tapping
    /// the same permanent twice is nonsense; CR 605.1 / 118.12 — each cost
    /// is paid once).
    /// </summary>
    public bool CanPay(Player caster)
    {
        if (caster == null) return false;

        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        foreach (var c in Chosen)
        {
            if (c == null) return false;
            if (c.Zone != ZoneType.Battlefield) return false;
            if (!ReferenceEquals(c.Controller, caster)) return false;
            if (!c.IsEffectivelyCreature()) return false;
            if (c.IsTapped) return false;
            if (!seen.Add(c)) return false;
        }

        return true;
    }

    /// <summary>
    /// CR 702.51a + CR 605.1 — tap each chosen creature. The cast flow has
    /// already settled mana-ability activations (the agent's
    /// ChooseManaSources prompt fires AFTER the additional-cost loop), so
    /// tapping here happens strictly after any tap-for-mana on the same
    /// creature could have occurred (CR 601.2g cost-payment order).
    ///
    /// Returns false on illegal selection. Already-paid creatures (tapped
    /// mid-flight by an outside effect) are NOT untapped — the cost
    /// short-circuits and reports failure so the cast flow can rewind
    /// per CR 601.2g.
    /// </summary>
    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;

        using (Majik.Core.Primitives.Fx.ChangeTogether(caster))
        {
            foreach (var c in Chosen)
            {
                Majik.Core.Primitives.Fx.Tap(c, caster, asCost: true);
            }
        }

        return true;
    }

    /// <summary>
    /// The mana left once the chosen creatures pay their part (CR 702.51a:
    /// each pays for {1} or for one mana of that creature's colour). The
    /// player may assign them either way; the result is the same or easier to
    /// pay when a creature pays for a coloured mana of its colour while one is
    /// left, and for generic mana otherwise, because the mana that pays the
    /// rest then has fewer colours to match. Creatures with fewer colours in
    /// the cost are assigned first, so one that could pay for a coloured mana
    /// is not left with nothing to pay for. A creature that can pay for
    /// nothing leaves the cost as it is.
    ///
    /// <para>X is announced before this runs (CR 601.2b, 601.2f), so the
    /// generic mana here includes it.</para>
    /// </summary>
    public ManaCost ApplyTo(ManaCost printedCost)
    {
        if (printedCost == null) throw new ArgumentNullException(nameof(printedCost));

        var generic = printedCost.Generic;
        var w = printedCost.White;
        var u = printedCost.Blue;
        var b = printedCost.Black;
        var r = printedCost.Red;
        var g = printedCost.Green;

        int ColoursInTheCost(Permanent creature)
        {
            var its = CardColors.GetColors(creature);
            return (printedCost.White > 0 && its.Contains(ManaColor.White) ? 1 : 0)
                + (printedCost.Blue > 0 && its.Contains(ManaColor.Blue) ? 1 : 0)
                + (printedCost.Black > 0 && its.Contains(ManaColor.Black) ? 1 : 0)
                + (printedCost.Red > 0 && its.Contains(ManaColor.Red) ? 1 : 0)
                + (printedCost.Green > 0 && its.Contains(ManaColor.Green) ? 1 : 0);
        }

        foreach (var c in Chosen.Where(c => c != null).OrderBy(ColoursInTheCost))
        {
            var colours = CardColors.GetColors(c);

            if (w > 0 && colours.Contains(ManaColor.White)) { w--; continue; }
            if (u > 0 && colours.Contains(ManaColor.Blue))  { u--; continue; }
            if (b > 0 && colours.Contains(ManaColor.Black)) { b--; continue; }
            if (r > 0 && colours.Contains(ManaColor.Red))   { r--; continue; }
            if (g > 0 && colours.Contains(ManaColor.Green)) { g--; continue; }
            // CR 702.51a — a creature pays generic or coloured mana, never {C} or {S}.
            if (generic > printedCost.Colorless + printedCost.Snow) generic--;
        }

        // #3718 — hybrid, Phyrexian and {C} pips are kept: convoke here
        // reduces only generic and coloured pips.
        return printedCost.WithPlainPips(generic, w, u, b, r, g);
    }


    /// <summary>
    /// Convenience: enumerate untapped creatures the caster currently
    /// controls. Mirrors the bot's selection-source helper used by
    /// <see cref="Majik.Core.Players.Agents.ConvokeAltCostProbe"/>.
    /// Returned in battlefield-iteration order. Excludes the spell being
    /// cast (per CR 702.51 — "creatures YOU control"; the spell's own
    /// card is in hand or being moved, not yet on the battlefield).
    /// </summary>
    public static IReadOnlyList<Permanent> AvailableCreatures(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        // CR 702.51a + 109.5 — "an untapped creature you control": every
        // battlefield permanent the caster controls that is a creature now
        // (CR 613.1d), so a land animated into a creature can be tapped and a
        // creature card that stopped being a creature cannot.
        return caster.Zones.Battlefield.GetCards()
            .Creatures()
            .Where(c => !c.IsTapped
                        && ReferenceEquals(c.Controller, caster))
            .ToList();
    }
}
