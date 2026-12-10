using Majik.Core.Decisions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game.Proposals;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.Game.Activating;

/// <summary>One lettered step of CR 602.2.</summary>
internal interface IActivationStage
    : IStage<ActivationProposal, ActivationStageContext>, IDryStage<ActivationProposal, ActivationDryContext>;

/// <summary>What an activation's dry run reads: the game as the player with
/// priority sees it, and the mana they could make.</summary>
internal sealed record ActivationDryContext(GameContext Game, ManaAvailability Mana);

/// <summary>Why an ability can't be activated now: the engine's sentence, and
/// the few words the offer shows (Majik-Gaming-LLC/majik.client#114).</summary>
internal sealed record ActivationRefusal(string Brief, string Message);

/// <summary>
/// CR 601.2f, 602.2b — what an activation costs with the targets chosen for it:
/// the one pricing of an activated ability. The check that it can be paid
/// (602.2a, and so the offer) and the total locked in at 601.2f both read it.
/// </summary>
internal static class ActivationTotal
{
    public static TotalCost Of(
        IReadOnlyList<ICost> costs, Player activator, ICard? source, IReadOnlyList<IReadOnlyList<object>> targets) =>
        TotalCost.Of(costs, activator, ManaSpendContext.ForAbilityCost(source), "this ability", targets);

    public static bool IsPayable(
        TotalCost total, IReadOnlyList<ICost> costs, PaymentContext payer, ManaAvailability mana, ICard? source) =>
        Majik.Core.Payments.Payment.IsPayable(
            total, payer with { Exclude = TotalCost.SourceSpentBy(costs, source) }, mana, source);

    /// <summary>Whether the total with a target as the first one chosen can be
    /// paid; null when no cost reads the targets.</summary>
    public static Func<object, bool>? PayableTargets(ActivationProposal proposal, ManaAvailability mana)
    {
        if (!ReadsTargets(proposal.Costs)) return null;
        var source = proposal.What.Source as ICard;
        return target => IsPayable(
            Of(proposal.Costs, proposal.Activator, source, [[target]]), proposal.Costs, proposal.Payer, mana, source);
    }

    private static bool ReadsTargets(IReadOnlyList<ICost> costs) =>
        costs.OfType<ManaCostCost>().Any(c => c.ReadsTargets);

    /// <summary>The totals the legal choices of targets give, before one is
    /// made (CR 601.2c). One total when no cost reads the targets, or there is
    /// no target to try. A cost that does is read per target of the first
    /// request; no ability's cost reads more than that.</summary>
    public static IEnumerable<TotalCost> Possible(Activatable what, Player activator, GameContext game)
    {
        var source = what.Source as ICard;
        IReadOnlyList<object> legal =
            what.TargetRequests is [var first, ..] && ReadsTargets(what.Costs)
                ? TargetEvaluator.Candidates(first.Spec, game, new TargetChooser(activator, what.Source, SourceIsSpell: false))
                : [];
        return legal.Count == 0
            ? [Of(what.Costs, activator, source, [])]
            : legal.Select(target => Of(what.Costs, activator, source, [[target]]));
    }
}

/// <summary>
/// CR 602.2a — the player announces the activation. Whether they may begin to
/// (CR 602.5), and whether the cost can be paid at all (CR 602.2b), is asked
/// first, before any choice: for a cost that depends on the targets, whether
/// some legal choice of them makes it payable. A choice that does not is
/// reversed (CR 732.1).
/// </summary>
internal sealed class ProposeTheAbility : IActivationStage
{
    public string Rule => "602.2a";

    public Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        if (WhyNotBegin(proposal, context.Game, new ManaAvailability(proposal.Payer)) is { } refused)
            throw new InvalidOperationException(refused.Message);

        proposal.What.KeepChoices(context.Journal);
        return Task.FromResult(Begun(proposal));
    }

    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) =>
        WhyNotBegin(proposal, context.Game, context.Mana) is { } refused
            ? new DryStep<ActivationProposal>(proposal, refused.Brief)
            : Begun(proposal);

    private static ActivationProposal Begun(ActivationProposal proposal) => proposal with
    {
        SourceObject = (proposal.What.Source as Card)?.Ref,
        Costs = proposal.What.Costs,
    };

    private static ActivationRefusal? WhyNotBegin(ActivationProposal proposal, GameContext game, ManaAvailability mana)
    {
        var (what, activator) = (proposal.What, proposal.Activator);
        if (what.WhyNot(activator, game) is { } why) return why;

        // The mana may come from the pool or untapped sources, one auto-pay
        // does not use among them, read under the ability's spend context
        // (CR 106.6).
        var source = what.Source as ICard;
        TotalCost? cheapest = null;
        foreach (var priced in ActivationTotal.Possible(what, activator, game))
        {
            if (ActivationTotal.IsPayable(priced, what.Costs, proposal.Payer, mana, source)) return null;
            if (cheapest is null || priced.Mana.CheapestTotal < cheapest.Mana.CheapestTotal) cheapest = priced;
        }
        var total = cheapest!;

        // CR 302.6 — a {T} cost: the source is tapped, or a creature with summoning sickness.
        var brief = what.Costs.Any(c => c is AdditionalCost { CostType: AdditionalCostType.Tap } tap && !tap.CanPay(activator))
            ? source is Permanent { IsTapped: true } ? "Tapped" : "Summoning sick"
            : total.Parts.All(part => part.CanPay(activator)) ? "Not enough mana" : "Can't pay the cost";
        return new(brief, $"Cannot activate {what.SourceName}: " +
            (total.ManaToPay.TotalValue == 0
                ? "its cost cannot be paid now (CR 602.2b)."
                : $"its cost {total.ManaToPay.ToBraceString()} cannot be paid with the mana available (CR 602.2b, 107.4e)."));
    }
}

/// <summary>CR 601.2b — the value of X in the activation cost (CR 107.3).</summary>
internal sealed class AnnounceActivationChoices : IActivationStage
{
    public string Rule => "601.2b";

    public async Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        if (!VariableXCostExpansion.HasVariableX(proposal.Costs) || proposal.What.Source is not ICard source)
            return proposal;
        var x = await AgentDecisions.Of(context.Agent).Ask(new ChooseNumber(
            proposal.Activator, new DecisionContext(DecisionReason.X) { View = context.Game, Source = source }), ct)
            .ConfigureAwait(false);
        proposal.What.Announced(x);
        return proposal with { Costs = VariableXCostExpansion.Expand(proposal.Costs, x) };
    }

    /// <summary>The dry run: X may be 0, which 602.2a's check priced.</summary>
    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) => proposal;
}

/// <summary>CR 601.2c — the targets, through the pipeline a spell's go through:
/// the legal pool for every seat, each choice checked against it, and an
/// activation without its required targets refused. For a cost that depends on
/// the target, the pool is the targets whose total can be paid, as a cast's is
/// (<see cref="Casting.TargetPricedCost"/>), so an offered activation can be
/// completed.</summary>
internal sealed class ChooseActivationTargets : IActivationStage
{
    public string Rule => "601.2c";

    public async Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        var chosen = await TargetCollection.CollectAsync(
            proposal.What.TargetRequests, card: null, context.Game, context.Agent, throwOnInsufficient: true, ct,
            labelSource: proposal.What.Source, verb: "activate", chooser: proposal.Activator,
            payable: ActivationTotal.PayableTargets(proposal, new ManaAvailability(proposal.Payer))).ConfigureAwait(false);
        proposal.What.Chose(chosen);
        return proposal with { Targets = chosen };
    }

    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) =>
        TargetFeasibility.HasLegalTargets(proposal.What.TargetRequests, context.Game, proposal.What.Source)
            ? proposal
            : new DryStep<ActivationProposal>(proposal, "No legal targets");
}

/// <summary>CR 601.2d — the division of damage among the targets.</summary>
internal sealed class DivideActivationAmongTargets : IActivationStage
{
    public string Rule => "601.2d";

    public async Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        if (proposal.What.DamageDivision is not { } spec || proposal.What.Source is not ICard source) return proposal;
        var slot = spec.TargetSlotIndex;
        var among = slot >= 0 && slot < proposal.Targets.Count ? proposal.Targets[slot] : Array.Empty<object>();
        var division = await DamageDivisionDefaults
            .PromptAsync(context.Agent, context.Game, source, spec.TotalDamage, among, ct).ConfigureAwait(false);
        if (division is not null) proposal.What.Divided(division);
        return proposal with { Division = division };
    }

    /// <summary>The dry run: any targets can be given a share.</summary>
    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) => proposal;
}

/// <summary>CR 601.2e — the game checks that the proposed ability can legally
/// be activated.</summary>
internal sealed class CheckActivationLegality : IActivationStage
{
    public string Rule => "601.2e";

    public Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct) =>
        proposal.What.WhyNot(proposal.Activator, context.Game) is { } why
            ? throw new InvalidOperationException(why.Message)
            : Task.FromResult(proposal);

    /// <summary>The dry run: nothing has been chosen that changes what 602.2a
    /// asked.</summary>
    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) => proposal;
}

/// <summary>CR 601.2f — the total cost, locked in: the one type a spell's total
/// is (<see cref="TotalCost"/>).</summary>
internal sealed class DetermineActivationCost : IActivationStage
{
    public string Rule => "601.2f";

    public Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        var source = proposal.What.Source as ICard;
        return Task.FromResult(proposal with
        {
            ToPay = ActivationTotal.Of(proposal.Costs, proposal.Activator, source, proposal.Targets),
        });
    }

    /// <summary>The dry run: 602.2a priced every total the legal targets give.</summary>
    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) => proposal;
}

/// <summary>
/// CR 601.2g for an ability (<see cref="ManaAbilitiesStage{TProposal,TContext}"/>):
/// what is asked before the mana abilities are activated is which permanents
/// and cards the other costs take, and how the mana is paid.
/// </summary>
internal sealed class ActivationManaAbilities : ManaAbilitiesStage<ActivationProposal, ActivationStageContext>, IActivationStage
{
    protected override ActivationProposal Activated(ActivationProposal proposal, ProducedMana mana) =>
        proposal with { Mana = mana };

    /// <summary>The dry run: 602.2a showed the mana can be made.</summary>
    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) => proposal;

    protected override async Task<PaymentChoice<ActivationProposal>> ChooseHowToPayAsync(
        ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        var source = proposal.What.Source as ICard;
        // CR 601.2h / 701.21a — which creature a "sacrifice a creature" cost
        // takes, which card a discard takes.
        await SacrificeCostPrompt.ChooseForCostsAsync(
            proposal.Costs, proposal.Activator, proposal.What.Source, Majik.Core.Decisions.AgentDecisions.Of(context.Agent), context.Game, ct).ConfigureAwait(false);
        // CR 732.1 — nothing is left to announce: the cancel of the prompts
        // above ends here, and the payment prompt has its own.
        context.Announcing.Dispose();

        var paying = proposal.Payer with { Exclude = TotalCost.SourceSpentBy(proposal.Costs, source) };
        var plan = await Majik.Core.Payments.Payment.ChooseAsync(
                proposal.ToPay!, paying, source, Majik.Core.Decisions.AgentDecisions.Of(context.Agent), context.Game, ct).ConfigureAwait(false)
            ?? throw new CastCancelledException();
        return new(proposal with { Context = paying, Plan = plan }, proposal.ToPay!);
    }
}
