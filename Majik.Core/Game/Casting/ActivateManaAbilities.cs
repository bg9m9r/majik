using Majik.Core.Decisions;
using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game.Proposals;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2g for a spell (<see cref="ManaAbilitiesStage{TProposal,TContext}"/>):
/// what is asked before the mana abilities are activated is what delve,
/// improvise and convoke pay, the mana abilities, and what each other cost
/// takes.
/// </summary>
internal sealed class ActivateManaAbilities : ManaAbilitiesStage<CastProposal, CastStageContext>, ICastStage
{
    protected override CastProposal Activated(CastProposal proposal, ProducedMana mana) => proposal with { Mana = mana };

    protected override async Task<PaymentChoice<CastProposal>> ChooseHowToPayAsync(
        CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var (card, caster, alternative, payment) = (proposal.Card, proposal.Caster, proposal.Alternative, proposal.Payment);
        var (agent, ctx) = (context.Agent, context.Game);
        var paymentContext = payment?.Context ?? PaymentContext.For(caster);

        // CR 702.51a / 702.66a / 702.126a — what pays part of the locked-in total.
        var spend = CastSpend.For(card, caster, alternative, chosenX: proposal.X);
        var parts = await TotalCostPayments.ChooseAsync(
            card, caster, agent, ctx, proposal.Total!.Mana, proposal.Additional, alternative,
            (rest, tapped) => new ManaAvailability(paymentContext)
                .CanPayWithAnySource(rest, spend.Withholding(tapped), card),
            ct).ConfigureAwait(false);
        var additional = proposal.Additional.AddRange(parts);
        var total = proposal.Total.PaidWith(parts);
        RequireEachPartPaysOneMana(card, total);

        var cost = total;
        var plan = PaymentPlan.Empty;
        // What the chosen mana abilities themselves sacrifice.
        var usedUp = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        if (payment is null)
        {
            await AgentDecisions.Of(agent).Ask(new Pay(
                caster,
                new DecisionContext(DecisionReason.Mana) { View = ctx, Source = card },
                new PaymentRequest(cost, paymentContext, card)), ct).ConfigureAwait(false);
            cost = cost.WithoutMana();
        }
        else if (payment.AsksPlayer)
        {
            plan = await CastPayment.ChooseAsync(cost, paymentContext, card, context.Stack.FindCast(card)?.Id,
                agent, ctx, usedUp, ct).ConfigureAwait(false);
        }
        else if (!total.ManaToPay.IsZero)
        {
            plan = Majik.Core.Payments.Payment.Propose(cost, paymentContext)
                ?? await Majik.Core.Payments.Payment.AskAsync(
                    new PaymentRequest(cost, paymentContext, card), Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, usedUp, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Cannot cast {card.Name}: mana payment failed (CR 601.2h).");
        }
        foreach (var use in plan.Activations)
        {
            if (Majik.Core.Payments.Payment.SourceUsedUp(use, paymentContext) is { } source) usedUp.Add(source);
        }

        await ChooseWhatTheOtherCostsTakeAsync(proposal, additional, usedUp, plan, paymentContext, context, ct);

        return new(proposal with
        {
            Additional = additional,
            Total = total,
            Context = paymentContext,
            ToPay = cost.WithComponents(additional),
            Plan = plan,
        }, cost);
    }

    /// <summary>
    /// The dry run: some way pays the locked-in total — the mana alone, or
    /// with delve, improvise or convoke paying part of it (the payments the
    /// live step asks for), leaving enough sources after what a sacrifice cost
    /// takes. What an alternative cost takes is judged at 601.2a
    /// (<see cref="IAlternativeCost.CanCastFor"/>): its choices are not made yet.
    /// </summary>
    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context)
    {
        var (card, caster, alternative) = (proposal.Card, proposal.Caster, proposal.Alternative);
        var total = proposal.Total!;
        var spend = CastSpend.For(card, caster, alternative, chosenX: proposal.X);
        var sacrifices = proposal.Additional.OfType<ISacrificeChoiceCost>().ToList();
        if (Pays(total.Match, spend)) return proposal;
        foreach (var plan in TotalCostPayments.Plans(card, caster, total.Mana, alternative))
        {
            var rest = total.SpendAsAnyColor ? plan.Rest.WithColoredFoldedToGeneric() : plan.Rest;
            if (Pays(rest, spend.Withholding(plan.Tapped))) return proposal;
        }
        return new(proposal,
            $"Cannot cast {card.Name}: its total cost {total.Mana.ToBraceString()} cannot be paid (CR 601.2g-h).");

        bool Pays(ManaCost mana, Mana.ManaSpendContext under) =>
            sacrifices.Count == 0
                ? context.Mana.CanPayWithAnySource(mana, under, card)
                : SacrificeLeavesPayable.Of(context.Mana, mana, under, card, caster, sacrifices);
    }

    /// <summary>CR 601.2h — each exiled card or tapped permanent pays one mana:
    /// a payment that names more than the total has mana for is refused.</summary>
    private static void RequireEachPartPaysOneMana(ICard card, TotalCost total)
    {
        var left = total.Mana;
        foreach (var part in total.PaidAnotherWay)
        {
            var rest = part.PayPartOf(left);
            if (left.CheapestTotal - rest.CheapestTotal != part.PaidWith.Count)
            {
                throw new InvalidOperationException(
                    $"Cannot cast {card.Name}: {part.Description} names {part.PaidWith.Count} to pay with, "
                    + $"but only {left.CheapestTotal - rest.CheapestTotal} mana of {left} can be paid that way (CR 601.2h).");
            }
            left = rest;
            // The number delve exiles, for a permanent that counts them as it
            // enters (Murktide Regent).
            if (part is DelveCost delve && card is Card concrete) concrete.SetPendingDelveExiledCount(delve.ReductionAmount);
        }
    }

    /// <summary>CR 601.2h — which permanents and cards the costs that are not
    /// mana take. A permanent a chosen mana ability sacrifices is gone before
    /// they are paid, and one it taps cannot be tapped for them: neither is
    /// offered.</summary>
    private static async Task ChooseWhatTheOtherCostsTakeAsync(
        CastProposal proposal, IReadOnlyList<IAdditionalCost> additional, HashSet<ICard> usedUp, PaymentPlan plan,
        PaymentContext paymentContext, CastStageContext context, CancellationToken ct)
    {
        var (card, caster, alternative) = (proposal.Card, proposal.Caster, proposal.Alternative);
        var (agent, ctx) = (context.Agent, context.Game);
        var tapped = new HashSet<ICard>(usedUp, ReferenceEqualityComparer.Instance);
        foreach (var use in plan.Activations)
        {
            if (Majik.Core.Payments.Payment.SourceOf(use, paymentContext) is { } source) tapped.Add(source);
        }

        // "Sacrifice [permanents] rather than pay this spell's mana cost", built
        // without them chosen.
        if (alternative is SacrificeRatherThanPayAlternativeCost { Chosen: null } sacrificeInstead)
            await SacrificeCostPrompt.ChooseAsync(sacrificeInstead, sacrificeInstead.Description, caster, card, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx,
                ct, usedUp).ConfigureAwait(false);

        // CR 702.138a — escape's other graveyard cards; what delve exiles is not offered again.
        if (alternative is IChooseCardsCost { ChosenCards: null } exiles)
        {
            var taken = new HashSet<ICard>(
                additional.OfType<IPaysPartOfTotal>().SelectMany(p => p.PaidWith), ReferenceEqualityComparer.Instance);
            taken.UnionWith(usedUp);
            await SacrificeCostPrompt.ChooseCardsAsync(exiles, caster, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, taken, ct).ConfigureAwait(false);
        }

        if (alternative != null && !alternative.CanPayAtCast(card, caster))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: {alternative.Description} can no longer be paid (CR 601.2h).");
        }

        await AdditionalCostChooserPrompt.PromptForChoicesAsync(additional, caster, agent, ctx, ct, usedUp, tapped)
            .ConfigureAwait(false);
    }
}
