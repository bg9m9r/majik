using Majik.Core.Decisions;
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

using Majik.Core.Game.Proposals;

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

        // Every additional cost of the cast that is announced. The one the game
        // itself adds to a cast from the command zone (the commander tax, CR
        // 903.8) is not a choice: CostReduction.TotalCost adds it to each total
        // below and to the one locked in at CR 601.2f.
        if (CastCosts.WhyNot(proposal, ctx, out var announced) is { } notItsCost)
        {
            throw new InvalidOperationException(notItsCost);
        }
        var additional = EveryAdditionalCost(definition, announced);
        if (WhyCantPay(additional, caster, card) is { } unpayable) throw new InvalidOperationException(unpayable);

        await SacrificeCostPrompt.ChooseCostOptionsAsync(
            additional, caster, card, agent, ctx, reask,
            () => new ManaAvailability(proposal.Payment?.Context ?? PaymentContext.For(caster)).CanPayWithAnySource(
                proposal.Payment is null ? ManaCost.Zero
                    : CostReduction.TotalCost(card, caster, ctx.AllPlayers, alternative, additional),
                CastSpend.For(card, caster, alternative, additional), card),
            ct).ConfigureAwait(false);

        // CR 702.174 — a promised gift can change the targets, so it comes first.
        var giftRecipient = await PromptForGiftRecipientAsync(card, caster, ctx, agent, ct);

        // CR 700.2 — modes. CR 702.120a — escalate costs for each mode beyond the first.
        var modes = await PromptForModesAsync(definition, card, caster, ctx, agent, ct);
        if (definition.Escalate is { } escalate && modes.Count > 1)
        {
            var baseMana = proposal.Payment is null
                ? ManaCost.Zero
                : CostReduction.TotalCost(card, caster, ctx.AllPlayers, alternative, additional,
                    xValue: definition.XInManaCost ? proposal.FixedX : null);
            BuildAndPrecheckEscalateCosts(escalate, card, caster, modes.Count - 1, additional, baseMana,
                CastSpend.For(card, caster, alternative));
        }

        // CR 107.3b — a printed alternative cost's objects are chosen before X
        // is read: a Shoal's exiled card defines it.
        await AlternativeCostChoice.ChooseAsync(alternative, caster, card, agent, ctx, reask, ct)
            .ConfigureAwait(false);

        var x = proposal.FixedX
            ?? await PromptForXAsync(definition, card, caster, ctx, agent, alternative, additional, ct);

        if (context.Stack.FindCast(card) is { } inProgress)
            inProgress.AnnouncedManaValue = Rules.SpellManaValue.With(card, x ?? 0);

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

    /// <summary>
    /// The dry run: every additional cost can be paid, some mode can be
    /// chosen, and X is the least the spell can be announced with (0 unless a
    /// "can't cast" effect rules it out, CR 601.3a).
    /// </summary>
    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context)
    {
        var (card, caster, definition, alternative) =
            (proposal.Card, proposal.Caster, proposal.Definition, proposal.Alternative);
        if (CastCosts.WhyNot(proposal, context.Game, out var announced) is { } notItsCost) return new(proposal, notItsCost);
        var additional = EveryAdditionalCost(definition, announced);
        if (WhyCantPay(additional, caster, card) is { } unpayable) return new(proposal, unpayable);
        if (WhyNoMode(definition, card, context.Game, out _) is { } modeless) return new(proposal, modeless);
        var least = CostReduction.LeastAllowedX(card, caster, alternative) ?? 0;
        var cost = CostReduction.TotalCost(card, caster, context.Game.AllPlayers, alternative, additional);
        return proposal with
        {
            Additional = additional.ToImmutableList(),
            X = proposal.FixedX ?? (alternative as IAlternativeCostWithX)?.X ?? (least > 0 ? least
                : SpellX.IsAnnounced(definition, cost) ? null : SpellX.Unannounced(definition, card, alternative)),
        };
    }

    /// <summary>The costs the spell prints and the ones announced for this cast.</summary>
    private static List<IAdditionalCost> EveryAdditionalCost(
        SpellDefinition definition, IReadOnlyList<IAdditionalCost> offered) =>
        [.. definition.AdditionalCostsOrEmpty, .. offered];

    /// <summary>CR 601.2b / 601.2h — why one of the additional costs cannot be
    /// paid, or null. Pays nothing: every cost is paid in <see cref="PayCosts"/>.
    /// The spell itself is not part of what pays them.</summary>
    private static string? WhyCantPay(IReadOnlyList<IAdditionalCost> additional, Player caster, ICard card)
    {
        foreach (var part in additional)
        {
            CostWithSource.Bind(part, card);
            if (part is IObjectSelectionCost selected) selected.Selection.Bind(caster, card);
            if (!part.CanPayToCast(caster, card)) return $"Cannot pay additional cost: {part.Description}";
        }
        return null;
    }

    /// <summary>CR 601.2c / 700.2 — why too few modes can be chosen, or null.</summary>
    private static string? WhyNoMode(
        SpellDefinition definition, ICard card, GameContext ctx, out IReadOnlyList<string?> unavailable)
    {
        unavailable = Array.Empty<string?>();
        if (definition.Modes.Count == 0) return null;
        unavailable = SpellCastFlow.ModeUnavailableReasons(definition, ctx, card);
        return unavailable.Count(r => r == null) >= Math.Max(1, definition.MinModes)
            ? null
            : $"Cannot cast {card.Name}: no mode can be chosen (CR 601.2c / 700.2) — "
                + string.Join(" ", unavailable.Where(r => r != null));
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
        var chosen = await AgentDecisions.Of(agent).Ask(DeclarativeChoice.Of(caster, ctx, giftRequest), ct);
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
    /// modal.</summary>
    private static async Task<IReadOnlyList<int>> PromptForModesAsync(
        SpellDefinition definition, ICard card, Player caster, GameContext ctx, IPlayerAgent agent, CancellationToken ct)
    {
        if (definition.Modes.Count == 0) return Array.Empty<int>();

        // CR 601.2c / 700.2 — too few choosable modes makes the cast illegal
        // whatever is picked: the question would have no legal answer, so it
        // is not asked of any seat and the cast is reversed here (the caller
        // rewinds it, CR 732.1; #4610).
        if (WhyNoMode(definition, card, ctx, out var unavailable) is { } modeless)
        {
            throw new InvalidOperationException(modeless);
        }
        var (min, max) = definition.IsMultiMode ? (definition.MinModes, definition.MaxModes) : (1, 1);
        return await AgentDecisions.Of(agent).Ask(new ChooseOption(
            caster, new DecisionContext(DecisionReason.Modes) { View = ctx }, definition.Modes, min, max)
        {
            Unavailable = unavailable,
            Intents = definition.ModeIntents,
        }, ct);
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
        ManaCost baseManaCost,
        Mana.ManaSpendContext spend)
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
            && !new ManaAvailability(PaymentContext.For(caster))
                .CanPayWithAnySource(baseManaCost.Combine(escalateMana), spend, card))
        {
            throw new InvalidOperationException(
                $"Cannot pay Escalate cost ({escalate.Description}) for {card.Name}: " +
                $"insufficient resources for {extraModes} extra-mode payment(s).");
        }
        mergedAdditional.AddRange(built);
    }

    /// <summary>CR 601.2b. Choose X for the proposed spell.</summary>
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
        return await AgentDecisions.Of(agent).Ask(
            new ChooseNumber(caster, new DecisionContext(DecisionReason.X) { View = ctx, Source = card }), ct);
    }
}
