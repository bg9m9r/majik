using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

using Majik.Core.Game.Proposals;
using Majik.Core.Spells;

namespace Majik.Core.Game.Casting;

/// <summary>CR 601.2c — the targets of each chosen mode, in declaration order.</summary>
internal sealed class ChooseTargets : ICastStage
{
    public string Rule => "601.2c";

    public async Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var inProgress = context.Stack.FindCast(proposal.Card);
        Action<IReadOnlyList<IReadOnlyList<object>>>? progress =
            inProgress is null ? null : slots => inProgress.Targets = slots;
        var targets = await CollectTargetsAsync(
            proposal.Definition, proposal.Card, context.Game, context.Agent, proposal.Modes, ct, progress,
            PayableTargets(proposal, context), proposal.X ?? 0);
        if (inProgress is not null) inProgress.Targets = targets.ToArray();
        return proposal with { Targets = targets };
    }

    /// <summary>The dry run: enough legal targets exist, by the evaluation the
    /// prompts collect from. A gift may widen what can be targeted
    /// (CR 702.174), so the promise is tried too.</summary>
    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context)
    {
        var (card, definition) = (proposal.Card, proposal.Definition);
        // The dry run retains a minimum positive X for pricing. It is not
        // the choice that will be announced for the target (CR 601.2b–c).
        var knownX = proposal.FixedX ?? (proposal.Alternative as IAlternativeCostWithX)?.X
            ?? (proposal.X == 0 ? 0 : null);
        if (Targeting.TargetFeasibility.HasLegalTargets(definition, context.Game, card, knownX)) return proposal;
        if (card is IGiftClause && card is Card { HasGiftPromised: false } gift)
        {
            gift.SetHasGiftPromised(true);
            try
            {
                if (Targeting.TargetFeasibility.HasLegalTargets(definition, context.Game, card, knownX)) return proposal;
            }
            finally
            {
                gift.SetHasGiftPromised(false);
            }
        }
        return new(proposal, $"Cannot cast {card.Name}: there are not enough legal targets (CR 601.2c).");
    }

    /// <summary>For a total that depends on the target
    /// (<see cref="TargetPricedCost"/>): a cast with priority offers the
    /// targets whose total can be paid.</summary>
    private static Func<object, bool>? PayableTargets(CastProposal proposal, CastStageContext context)
    {
        if (!proposal.WithPriority || proposal.Card is not Card card
            || !TargetPricedCost.Applies(card, proposal.Definition)
            || proposal.Definition.TargetRequests[0].MaxTargets != 1) return null;
        var mana = new ManaAvailability(proposal.Payment!.Context);
        var spend = CastSpend.For(card, proposal.Caster, proposal.Alternative, proposal.Additional, chosenX: proposal.X);
        return target => TargetPricedCost.With(card, [target], () => mana.CanPayWithAnySource(
            CostReduction.TotalCost(card, proposal.Caster, context.Game.AllPlayers, proposal.Alternative,
                proposal.Additional, xValue: proposal.X),
            spend, card));
    }

    /// <summary>CR 601.2c — collect targets in declaration order, lazy-
    /// gathering candidate pools against the live ctx. Throws when the agent
    /// can't pick enough legal targets (cast is illegal).
    /// <para>
    /// CR 700.2d — for a MODAL spell (single- or multi-mode) whose target
    /// requests are index-aligned with its modes (one request per printed
    /// mode), only the CHOSEN modes are prompted for targets; unchosen modes
    /// keep an empty slot so per-mode index lookups in the EffectFactory stay
    /// aligned. When the request/mode counts don't line up (e.g. Cryptic
    /// Command, whose two requests cover only the first two of four modes) the
    /// whole request list is collected, preserving the legacy behaviour.
    /// </para>
    /// <para>
    /// CR 601.2c — a chosen mode's request has its minimum raised to its
    /// PRINTED minimum (<see cref="Targeting.TargetRequest.AsChosenMode"/>):
    /// the per-mode requests carry <c>MinTargets = 0</c> so an UNCHOSEN mode
    /// never gates the cast, but once a targeted mode IS chosen it demands its
    /// printed minimum (typically 1) — so an escalate-paid (or single-mode)
    /// targeted mode with no legal target makes the whole cast illegal and
    /// rewinds, instead of silently no-opping on resolution.
    /// </para></summary>

    private static async Task<List<IReadOnlyList<object>>> CollectTargetsAsync(
        SpellDefinition definition, ICard card, GameContext ctx, IPlayerAgent agent,
        IReadOnlyList<int> chosenModes, CancellationToken ct,
        Action<IReadOnlyList<IReadOnlyList<object>>>? progress = null,
        Func<object, bool>? payable = null,
        int announcedX = 0)
    {
        // CR 700.2d / CR 601.2c — mode-aware target collection for SPARSE
        // modal spells: the targeted modes are a SUBSET of the printed modes
        // and each targeting request carries an explicit ModeIndex tying it to
        // its printed mode (e.g. Cryptic Command — four modes, only modes 0 and
        // 1 are targeted). Collect a target ONLY for a chosen targeted mode,
        // raising its minimum to the printed minimum so a chosen targeted mode
        // with no legal target makes the whole cast illegal and rewinds, rather
        // than silently no-opping on resolution. The returned slots follow
        // ModalTargetLayout: mode by mode, one slot per request (at least one per
        // mode), so a mode with one request sits at Targets[ModeIndex] and a mode
        // with several (a fight mode) gets each of its requests, in order. This
        // generalizes the escalate/Charm rewind (CR 601.2c) to the
        // index-misaligned Cryptic / Command family.
        if (definition.Modes.Count > 0
            && definition.TargetRequests.Count > 0
            && definition.TargetRequests.All(r => r.ModeIndex.HasValue)
            && chosenModes.Count > 0)
        {
            var chosenModeSet = new HashSet<int>(chosenModes);
            var modeCount = definition.Modes.Count;
            var offsets = ModalTargetLayout.Offsets(modeCount, definition.TargetRequests, out var slotCount);
            var nextInMode = new int[modeCount];
            var perModeSparse = new IReadOnlyList<object>[slotCount];
            for (var s = 0; s < slotCount; s++)
            {
                perModeSparse[s] = Array.Empty<object>();
            }

            // #4349 — the prompts count the chosen modes' requirements.
            var sparseTotal = definition.TargetRequests.Count(r =>
                r.MaxTargets > 0 && r.ModeIndex!.Value >= 0 && r.ModeIndex.Value < modeCount
                && chosenModeSet.Contains(r.ModeIndex.Value));
            var sparseAsked = 0;
            foreach (var request in definition.TargetRequests)
            {
                var modeIdx = request.ModeIndex!.Value;
                if (modeIdx < 0 || modeIdx >= modeCount) continue;
                var slotIdx = offsets[modeIdx] + nextInMode[modeIdx]++;
                if (!chosenModeSet.Contains(modeIdx)) continue;

                // CR 601.2c — a CHOSEN targeted mode demands its printed
                // minimum; an agent that can't supply it makes the whole cast
                // illegal (throwOnInsufficient rewinds the cast).
                var oneSlot = await Targeting.TargetCollection.CollectAsync(
                    new[] { request.AsChosenMode() },
                    card, ctx, agent, throwOnInsufficient: true, ct,
                    requirementOffset: request.MaxTargets > 0 ? sparseAsked++ : sparseAsked,
                    requirementTotal: sparseTotal, announcedX: announcedX);
                perModeSparse[slotIdx] = oneSlot.Count > 0 ? oneSlot[0] : Array.Empty<object>();
                progress?.Invoke(perModeSparse.ToArray());
            }

            var sparseList = new List<IReadOnlyList<object>>(perModeSparse);
            if (card is Card concreteSparse)
            {
                concreteSparse.SetPendingCastTargets(sparseList);
            }
            return sparseList;
        }

        // CR 700.2d — mode-aware target collection for index-aligned modal
        // spells (single- OR multi-mode). Prompt only the chosen modes' slots;
        // fill the rest empty. Single-mode "Choose one" charms route here too
        // (chosenModes carries the single scalar pick), so a chosen targeted
        // charm mode with no legal target is illegal per CR 601.2c.
        if (definition.Modes.Count > 0
            && definition.TargetRequests.Count == definition.Modes.Count
            && chosenModes.Count > 0)
        {
            var chosenSet = new HashSet<int>(chosenModes);
            var perMode = new List<IReadOnlyList<object>>(definition.TargetRequests.Count);
            // #4349 — the prompts count the chosen modes' requirements.
            // A "no target" mode (MaxTargets 0) is not a requirement.
            var alignedTotal = Enumerable.Range(0, definition.TargetRequests.Count)
                .Count(i => chosenSet.Contains(i) && definition.TargetRequests[i].MaxTargets > 0);
            var alignedAsked = 0;
            for (var i = 0; i < definition.TargetRequests.Count; i++)
            {
                if (!chosenSet.Contains(i))
                {
                    perMode.Add(Array.Empty<object>());
                    continue;
                }
                // CR 601.2c — a CHOSEN mode demands its printed minimum; an
                // agent that can't supply it makes the whole cast illegal.
                var oneSlot = await Targeting.TargetCollection.CollectAsync(
                    new[] { definition.TargetRequests[i].AsChosenMode() },
                    card, ctx, agent, throwOnInsufficient: true, ct,
                    requirementOffset: definition.TargetRequests[i].MaxTargets > 0 ? alignedAsked++ : alignedAsked,
                    requirementTotal: alignedTotal, announcedX: announcedX);
                perMode.Add(oneSlot.Count > 0 ? oneSlot[0] : Array.Empty<object>());
                progress?.Invoke(perMode.ToArray());
            }

            if (card is Card concreteMulti && perMode.Count > 0)
            {
                concreteMulti.SetPendingCastTargets(perMode);
            }
            return perMode;
        }

        // PLAN 01 (Slice E) — one shared targeting pipeline. CR 601.2c: an
        // agent that can't supply enough legal targets makes the cast illegal,
        // so the spell path enforces min cardinality.
        var collectedTargets = await Targeting.TargetCollection.CollectAsync(
            definition.TargetRequests,
            card,
            ctx,
            agent,
            throwOnInsufficient: true,
            ct,
            progress,
            payable: payable, announcedX: announcedX);

        // CR 601.2f — stamp the freshly-picked targets onto the card so any
        // cost-reduction ability on the card itself can read them during cost
        // calculation (Mystical Dispute's "costs {2} less if it targets a blue
        // spell").
        if (card is Card concreteForTargets && collectedTargets.Count > 0)
        {
            concreteForTargets.SetPendingCastTargets(collectedTargets);
        }
        return collectedTargets;
    }
}
