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
/// improvise and convoke pay and which mana abilities to activate.
/// </summary>
internal sealed class ActivateManaAbilities : ManaAbilitiesStage<CastProposal, CastStageContext>, ICastStage
{
    protected override CastProposal Activated(CastProposal proposal, ProducedMana mana) => proposal with { Mana = mana };

    protected override async Task<PaymentChoice<CastProposal>> ChooseHowToPayAsync(
        CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var (card, caster, alternative, payment) = (proposal.Card, proposal.Caster, proposal.Alternative, proposal.Payment);
        var (agent, ctx) = (context.Agent, context.Game);
        var paymentContext = (payment?.Context ?? PaymentContext.For(caster)) with { Decisions = AgentDecisions.Of(agent) };

        // CR 702.51a / 702.66a / 702.126a — what pays part of the locked-in total.
        var spend = proposal.Total!.Spend;
        var parts = await TotalCostPayments.ChooseAsync(
            card, caster, agent, ctx, proposal.Total!.Mana, proposal.Additional, alternative,
            choice => new ManaAvailability(paymentContext)
                .CanPayWithAnySource(choice.Rest, choice.ReserveIn(spend), card),
            ct).ConfigureAwait(false);
        var additional = proposal.Additional.AddRange(parts);
        var total = proposal.Total.PaidWith(parts);
        if (parts.Count > 0) total = total.WithSpend(CastSpend.For(card, caster, alternative, additional, proposal.X));
        RequireEachPartPaysOneMana(card, total);

        var cost = total;
        var plan = PaymentPlan.Empty;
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
                agent, ctx, ct: ct).ConfigureAwait(false);
        }
        else if (!total.ManaToPay.IsZero)
        {
            plan = Majik.Core.Payments.Payment.Propose(cost, paymentContext)
                ?? await Majik.Core.Payments.Payment.AskAsync(
                    new PaymentRequest(cost, paymentContext, card), Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Cannot cast {card.Name}: mana payment failed (CR 601.2h).");
        }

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
        if (proposal.Additional.Exists(c => c is IChooseCostOption))
        {
            var choices = proposal.Additional.OfType<IChooseCostOption>().Distinct(ReferenceEqualityComparer.Instance)
                .Cast<IChooseCostOption>().ToArray();
            if (SacrificeCostPrompt.PayableOptions(choices, 0, proposal.Caster, proposal.Card,
                () => CanPayOption(proposal, context)).Any()) return proposal;
            return new(proposal, $"Cannot cast {proposal.Card.Name}: no payable cost option (CR 601.2b).");
        }
        if (CanPay(proposal, context, proposal.Total!)) return proposal;
        return new(proposal,
            $"Cannot cast {proposal.Card.Name}: its total cost {proposal.Total!.Mana.ToBraceString()} cannot be paid (CR 601.2g-h).");
    }

    internal static bool CanPayOption(CastProposal proposal, CastDryContext context, bool skipMana = false)
    {
        var total = DetermineTotalCost.Cheapest(proposal, context);
        return CanPay(proposal, context, skipMana ? total.WithoutMana() : total);
    }

    private static bool CanPay(CastProposal proposal, CastDryContext context, TotalCost total)
    {
        var (card, caster, alternative) = (proposal.Card, proposal.Caster, proposal.Alternative);
        var spend = total.Spend;
        if (Pays(total.Match, spend)) return true;
        foreach (var plan in TotalCostPayments.Plans(card, caster, total.Mana, alternative))
        {
            var rest = total.SpendAsAnyColor ? plan.Rest.WithColoredFoldedToGeneric() : plan.Rest;
            if (Pays(rest, plan.ReserveIn(spend))) return true;
        }
        return false;

        bool Pays(ManaCost mana, Mana.ManaSpendContext under) =>
            context.Mana.CanPayWithAnySource(mana, under, card);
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

}
