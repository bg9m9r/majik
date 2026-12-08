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

namespace Majik.Core.Game.Casting;

/// <summary>CR 601.2d — the division of an effect among the targets.</summary>
internal sealed class DivideAmongTargets : ICastStage
{
    public string Rule => "601.2d";

    /// <summary>The dry run: whatever was targeted can be given a share.</summary>
    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context) => proposal;

    public async Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct) =>
        proposal with
        {
            Division = await DivideDamageAsync(
                proposal.Definition, proposal.Card, proposal.Targets, context.Agent, context.Game, ct),
        };

    /// <summary>
    /// CR 601.2d / CR 119.4 — prompt the caster for the damage division of a
    /// "deals N damage divided as you choose among …" spell, immediately after
    /// targets are chosen (CR 601.2c). Returns null when the spell declares no
    /// <see cref="DamageDivisionSpec"/> or the divided target slot is empty
    /// (nothing to divide among) — in which case the EffectFactory falls back to
    /// its own default. Otherwise returns one <see cref="DamageAllocation"/> per
    /// chosen target, defensively normalised to a legal division (each ≥ 1,
    /// summing to the printed total).
    /// </summary>
    private static async Task<IReadOnlyList<DamageAllocation>?> DivideDamageAsync(
        SpellDefinition definition,
        ICard card,
        IReadOnlyList<IReadOnlyList<object>> collectedTargets,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct)
    {
        if (definition.DamageDivision is not { } spec) return null;

        var slot = spec.TargetSlotIndex;
        if (slot < 0 || slot >= collectedTargets.Count) return null;

        var targets = collectedTargets[slot];
        if (targets.Count == 0) return null;

        // CR 601.2d / CR 119.4 — shared with the triggered/activated dispatch
        // seam (TriggerManager) so the cast-time and trigger-time announcement
        // points never diverge.
        return await Players.Agents.DamageDivisionDefaults.PromptAsync(
            agent, ctx, card, spec.TotalDamage, targets, ct).ConfigureAwait(false);
    }
}
