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
using Majik.Core.Spells;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2b — the player announces the modes, the alternative and additional
/// costs they will pay, and X. Nothing is moved or paid.
/// </summary>
internal sealed class AnnounceChoices : ICastStage
{
    public string Rule => "601.2b";

    public async Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var (card, caster, definition, alternative) =
            (proposal.Card, proposal.Caster, proposal.Definition, proposal.Alternative);
        var (agent, ctx) = (context.Agent, context.Game);
        // A player asked to pay chooses again: a choice left on a printed cost
        // by an earlier cast is not this one's.
        var reask = proposal.Payment is { AsksPlayer: true };

        // Every additional cost of the cast. A cost the game itself adds to a
        // spell (the commander tax, CR 903.8) is appended here as one more
        // IAddsManaToTotalCost: each total below and the payment read this list,
        // for every way of casting (CR 118.9d).
        var additional = BuildAndPrecheckAdditionalCosts(definition, proposal.Offered, caster);

        await SacrificeCostPrompt.ChooseCostOptionsAsync(
            additional, caster, card, agent, ctx, reask,
            () => (proposal.Payment?.Context ?? PaymentContext.For(caster)).Search.CanPayWithAnySource(caster,
                CostReduction.TotalCost(card, caster, ctx.AllPlayers, alternative, additional),
                CastSpend.For(card, caster, alternative)),
            ct).ConfigureAwait(false);

        // CR 702.174 — a promised gift can change the targets, so it comes first.
        var giftRecipient = await PromptForGiftRecipientAsync(card, caster, ctx, agent, ct);

        // CR 700.2 — modes. CR 702.120a — escalate costs for each mode beyond the first.
        var modes = await PromptForModesAsync(definition, card, ctx, agent, ct);
        if (definition.Escalate is { } escalate && modes.Count > 1)
        {
            var baseMana = proposal.Payment is null
                ? ManaCost.Zero
                : CostReduction.TotalCost(card, caster, ctx.AllPlayers, alternative, additional,
                    xValue: definition.XInManaCost ? proposal.FixedX : null);
            BuildAndPrecheckEscalateCosts(escalate, card, caster, modes.Count - 1, additional, baseMana);
        }

        // CR 107.3b — a printed alternative cost's objects are chosen before X
        // is read: a Shoal's exiled card defines it.
        await AlternativeCostChoice.ChooseAsync(alternative, caster, card, agent, ctx, reask, ct)
            .ConfigureAwait(false);

        var x = proposal.FixedX
            ?? await PromptForXAsync(definition, card, caster, ctx, agent, alternative, additional, ct);
        if (x is { } stamped && card is Card concrete) concrete.SetPendingCastX(stamped);

        // CR 119.4 — an additional cost sized by X ("pay X life") learns X now.
        foreach (var variable in additional.OfType<IVariableXAdditionalCost>())
        {
            variable.SetX(x ?? 0);
            if (!variable.CanPay(caster))
            {
                throw new InvalidOperationException(
                    $"Cannot cast {card.Name}: {variable.Description} can't be paid (CR 119.4).");
            }
        }

        return proposal with
        {
            Additional = additional.ToImmutableList(),
            GiftRecipient = giftRecipient,
            Modes = modes,
            X = x,
        };
    }

    /// <summary>CR 601.2f / CR 601.2g — merge caller-supplied costs with
    /// definition-supplied costs and pre-check legality (no partial payment).
    /// Does NOT pay — the actual non-mana payment is deferred to the CR 601.2h
    /// point (after target collection, CR 601.2c) via
    /// <see cref="Payment.Execute"/>, so a targeting failure refunds nothing
    /// already paid because nothing has been paid yet (CR 731.1 rewind).</summary>
    private static List<IAdditionalCost> BuildAndPrecheckAdditionalCosts(
        SpellDefinition definition,
        IReadOnlyList<IAdditionalCost> additionalCosts,
        Player caster)
    {
        var mergedAdditional = new List<IAdditionalCost>();
        if (definition.AdditionalCosts is { Count: > 0 } defCosts)
        {
            mergedAdditional.AddRange(defCosts);
        }
        mergedAdditional.AddRange(additionalCosts);

        foreach (var pre in mergedAdditional)
        {
            if (!pre.CanPay(caster))
            {
                throw new InvalidOperationException(
                    $"Cannot pay additional cost: {pre.Description}");
            }
        }

        return mergedAdditional;
    }

    /// <summary>CR 701.59 — Bloomburrow Gift cast-time prompt. Promised gifts
    /// upgrade target predicates and are read at resolve time via
    /// Card.HasGiftPromised.</summary>
    private static async Task<Player?> PromptForGiftRecipientAsync(
        ICard card, Player caster, GameContext ctx, IPlayerAgent agent, CancellationToken ct)
    {
        if (card is not IGiftClause giftClause || card is not Card giftCardForPrompt)
        {
            return null;
        }
        var opponents = ctx.AllPlayers.Where(p => !ReferenceEquals(p, caster)).ToList();
        if (opponents.Count == 0) return null;

        // PLAN 01 (Slice G) — the bespoke ChooseGiftRecipientAsync prompt is
        // gone; the gift recipient is now an optional declarative PickOne over
        // the opponent pool, surfaced through the single ChooseAsync sink.
        // Empty result == decline the gift (CR 701.59 — "you may promise").
        var giftRequest = new ChoiceRequest(
            ChoiceKind.PickOne,
            giftClause.Description,
            Min: 0,
            Max: 1,
            Candidates: opponents.Cast<object>().ToList(),
            Intent: BotIntent.None,
            Optional: true);
        var chosen = await agent.ChooseAsync(ctx, giftRequest, ct);
        var giftRecipient = chosen.Count > 0 ? (Player)chosen[0] : null;
        if (giftRecipient != null)
        {
            giftCardForPrompt.SetHasGiftPromised(true);
        }
        return giftRecipient;
    }

    /// <summary>CR 700.2 / CR 700.2d — modal-spell mode prompt. Returns the
    /// chosen mode index set (one entry for "Choose one", N entries for
    /// "Choose one or more" / "Choose two"). Empty when the spell is not
    /// modal. Single-mode spells route through the scalar
    /// <see cref="IPlayerAgent.ChooseModeAsync"/> so existing agents /
    /// scripts keep their behaviour; multi-mode spells route through
    /// <see cref="IPlayerAgent.ChooseModesAsync"/>.</summary>
    private static async Task<IReadOnlyList<int>> PromptForModesAsync(
        SpellDefinition definition, ICard card, GameContext ctx, IPlayerAgent agent, CancellationToken ct)
    {
        if (definition.Modes.Count == 0) return Array.Empty<int>();

        var unavailable = SpellCastFlow.ModeUnavailableReasons(definition, ctx, card);

        // CR 601.2c / 700.2 — too few choosable modes makes the cast illegal
        // whatever is picked: the question would have no legal answer, so it
        // is not asked of any seat and the cast is reversed here (the caller
        // rewinds it, CR 732.1). A bot used to be asked all the same, and to
        // answer with a mode that cannot be chosen so that the cast was
        // reversed afterwards; the decisions channel refuses such an answer
        // (#4610).
        var choosable = unavailable.Count(r => r == null);
        if (choosable < Math.Max(1, definition.MinModes))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: no mode can be chosen (CR 601.2c / 700.2) — " +
                string.Join(" ", unavailable.Where(r => r != null)));
        }
        if (!definition.IsMultiMode)
        {
            var single = await agent.ChooseModeAmongAsync(
                ctx, definition.Modes, unavailable, definition.ModeIntents, ct);
            return new[] { single };
        }

        return await agent.ChooseModesAmongAsync(
            ctx, definition.Modes, definition.MinModes, definition.MaxModes,
            unavailable, definition.ModeIntents, ct);
    }

    /// <summary>CR 702.121 / CR 601.2f / CR 601.2g — build the escalate
    /// additional cost <paramref name="extraModes"/> times (one per mode
    /// chosen beyond the first) and pre-check affordability. Each instance is
    /// a fresh cost from <see cref="EscalateSpec.BuildPerModeCost"/>; the whole
    /// bill is affordability-checked up front so a shortfall can't leave a
    /// half-paid escalate. The built instances are appended to
    /// <paramref name="mergedAdditional"/> so downstream effect / cleanup
    /// machinery can read them AND so the deferred CR 601.2h payment pass
    /// (<see cref="Payment.Execute"/>) pays them alongside the other
    /// additional costs — after target collection, so a targeting failure
    /// aborts before any escalate discard / pay-life is committed. Throws
    /// <see cref="InvalidOperationException"/> when the total escalate cost
    /// can't be paid — making the cast illegal.</summary>
    private static void BuildAndPrecheckEscalateCosts(
        EscalateSpec escalate,
        ICard card,
        Player caster,
        int extraModes,
        List<IAdditionalCost> mergedAdditional,
        ManaCost baseManaCost)
    {
        if (extraModes <= 0) return;

        // CR 601.2g — confirm the WHOLE escalate bill is affordable BEFORE the
        // cast proceeds, so a shortfall can't leave a half-paid escalate (one
        // card discarded then the cast aborts). The aggregate probe counts the
        // depletable resource (hand size for discard, life for pay-life); when
        // no probe is supplied this is permissive and the per-cost CanPay guard
        // in the payment still catches a mid-sequence shortfall.
        if (!escalate.CanPayExtraModes(caster, extraModes))
        {
            throw new InvalidOperationException(
                $"Cannot pay Escalate cost ({escalate.Description}) for {card.Name}: " +
                $"insufficient resources for {extraModes} extra-mode payment(s).");
        }

        var escalateMana = ManaCost.Zero;
        var built = new List<IAdditionalCost>(extraModes);
        for (var i = 0; i < extraModes; i++)
        {
            var cost = escalate.BuildPerModeCost(card);
            built.Add(cost);
            if (cost is EscalateManaAdditionalCost manaCost)
            {
                escalateMana = escalateMana.Combine(manaCost.EscalateCost);
                continue;
            }
            if (!cost.CanPay(caster))
            {
                throw new InvalidOperationException(
                    $"Cannot pay Escalate cost ({escalate.Description}) for {card.Name}: " +
                    $"insufficient resources for {extraModes} extra-mode payment(s).");
            }
        }

        // CR 601.2f-g — mana escalate: the base cost plus every extra mode's
        // escalate mana must be affordable, by the cast path's check (floating
        // pool, else untapped sources), not by the floating pool alone.
        if (!escalateMana.IsZero
            && !PaymentContext.For(caster).Search.CanPayWithAnySource(caster, baseManaCost.Combine(escalateMana)))
        {
            throw new InvalidOperationException(
                $"Cannot pay Escalate cost ({escalate.Description}) for {card.Name}: " +
                $"insufficient resources for {extraModes} extra-mode payment(s).");
        }
        mergedAdditional.AddRange(built);
    }

    /// <summary>CR 601.2e + CR 202.3b — choose X and stamp it on the card so
    /// ETB-with-X-counters effects (Chalice of the Void, Walking Ballista)
    /// can read it without threading ChosenSpellParams.</summary>
    private static async Task<int?> PromptForXAsync(
        SpellDefinition definition, ICard card, Player caster, GameContext ctx, IPlayerAgent agent,
        IAlternativeCost? alternativeCost, IReadOnlyList<IAdditionalCost> mergedAdditional, CancellationToken ct)
    {
        // CR 601.2b / 107.3b — asked when the cost being paid has {X} (or the
        // definition's X sizes a non-mana cost); a spell that reads X but is
        // cast for a cost with no {X} has X = 0.
        var costBeingPaid = Majik.Core.Costs.CostReduction.TotalCost(
            card, caster, ctx.AllPlayers, alternativeCost, mergedAdditional);
        if (!SpellX.IsAnnounced(definition, costBeingPaid)) return SpellX.Unannounced(definition, card, alternativeCost);
        return await agent.ChooseXAsync(ctx, card, ct);
    }
}
