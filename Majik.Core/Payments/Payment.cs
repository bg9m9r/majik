using Majik.Core.Decisions;
using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>
/// CR 601.2g-h — the one way a <see cref="TotalCost"/> is paid: a
/// <see cref="PaymentPlan"/> is checked against it (<see cref="Validate"/>),
/// and only a plan that passes is carried out (<see cref="ExecuteAsync"/>, which
/// checks again, so no plan runs unchecked). <see cref="Propose"/> is the plan
/// the engine would choose; a player returns it or their own.
/// </summary>
public static class Payment
{
    /// <summary>
    /// Whether <paramref name="plan"/> pays <paramref name="cost"/>, as the
    /// game stands. Changes nothing.
    /// <list type="bullet">
    /// <item>Each mana ability named is one the payer can activate now
    /// (CR 605.3a), of a source no other cost of the same cast uses.</item>
    /// <item>Each unit assigned is in the pool once those abilities have made
    /// their mana, may be spent on this (CR 106.6) and is of a type its
    /// symbol takes (CR 107.4).</item>
    /// <item>The symbols paid are the cost's: one way to pay its hybrid
    /// symbols (CR 107.4e), with each Phyrexian symbol paid by mana or by the
    /// 2 life the plan names, which the payer can pay (CR 107.4f, 119.4).</item>
    /// <item>Every component that is not mana can be paid (CR 601.2h).</item>
    /// </list>
    /// </summary>
    public static PaymentCheck Validate(TotalCost cost, PaymentPlan plan, PaymentContext context)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        if (ManaProblem(cost, plan, context, out _) is { } problem) return new PaymentCheck(problem);
        return Unpayable(cost, context.Payer) is { } why ? new PaymentCheck(null, why) : PaymentCheck.Valid;
    }

    /// <summary>
    /// Pay <paramref name="cost"/> as <paramref name="plan"/> says. The plan
    /// is validated first; one that does not pay is refused with nothing done.
    /// Then the mana abilities are activated (CR 601.2g) and, once they all
    /// have been, the costs are paid (CR 601.2h): the units spent, each rider
    /// happening (CR 106.6); the life for Phyrexian symbols; every additional
    /// cost, what delve, improvise and convoke pay among them; the alternative
    /// cost's own payment.
    /// <para>A standalone payment keeps the mana from completed activations
    /// when their actual output cannot pay. A refused cost or an interrupted
    /// activation reverses its reversible activations (CR 732.1).</para>
    /// </summary>
    /// <exception cref="InvalidOperationException">A component that was
    /// payable when it was checked could not be paid.</exception>
    public static async ValueTask<PaymentReceipt> ExecuteAsync(TotalCost cost, PaymentPlan plan, PaymentContext context,
        GameContext? view = null, CancellationToken ct = default)
    {
        var mana = new ProducedMana(context.Payer);
        PaymentReceipt receipt;
        Majik.Core.Game.Proposals.PaidCosts? before = null;
        try
        {
            var refused = await ActivateForAsync(cost, plan, context, mana, view, ct).ConfigureAwait(false);
            if (refused is null && context.Decisions is { } decisions && view is not null && cost.Spend.ObjectCosts is not null)
            {
                if (Unpayable(cost, context.Payer) is { } why)
                    refused = Failed(why, new PaymentCheck(null, why), mana);
                else
                    cost = await ChooseObjectPartsAsync(cost, context, cost.Spend.ObjectCosts[0].Source,
                        decisions, view, ct).ConfigureAwait(false);
            }
            if (refused is null) before = Majik.Core.Game.Proposals.PaidCosts.Remember(cost, plan, context);
            receipt = refused ?? await PayActivatedAsync(cost, plan, context, mana, ct).ConfigureAwait(false);
            if (receipt.Paid) before?.Paid(); else before?.Undo();
            // CR 732.1: a standalone payer keeps resolved mana abilities if
            // their actual output falls short. A cast has its own reversal journal.
            if (refused is null && receipt.Check.IsValid) return receipt;
        }
        catch
        {
            before?.Undo();
            mana.Reverse();
            throw;
        }
        // CR 602.2b, 732.1 — a mana ability may have taken what a cost needs
        // (it tapped or sacrificed it): nothing is paid, and the mana
        // abilities activated for it are reversed.
        if (receipt.Paid || mana.IsEmpty) return receipt;
        mana.Reverse();
        return receipt with { Reversed = true };
    }

    /// <summary>CR 601.2g — validate the plan, then activate its mana
    /// abilities, before any cost is paid. Null when every one was activated;
    /// else why not, with nothing paid. <paramref name="mana"/> holds what was
    /// activated either way.</summary>
    internal static async Task<PaymentReceipt?> ActivateForAsync(
        TotalCost cost, PaymentPlan plan, PaymentContext context, ProducedMana mana, GameContext? view, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        if (ManaProblem(cost, plan, context, out var uses) is { } problem)
            return Failed(ManaFailure(cost), new PaymentCheck(problem), mana);
        if (Unpayable(cost, context.Payer) is { } why)
            return Failed(why, new PaymentCheck(null, why), mana);
        return await ActivateAsync(cost, plan, uses, context, mana, view, ct).ConfigureAwait(false)
            ? null : Failed(ManaFailure(cost), PaymentCheck.Valid, mana);
    }

    /// <summary>
    /// CR 601.2h — pay the costs, once the mana abilities have been activated.
    /// Everything is checked before anything is paid: a mana ability may have
    /// used up what a cost needs (a card it discards, life it takes).
    /// <para>When a mana ability made other mana than it said it would, the
    /// units the plan names may not be there: the mana that is there pays, by
    /// the default choice, or nothing is paid.</para>
    /// </summary>
    private static PaymentReceipt PayActivated(
        TotalCost cost, PaymentPlan plan, PaymentContext context, ProducedMana mana)
    {
        var receipt = SpendMana(cost, plan, context, mana);
        if (!receipt.Paid) return receipt;
        var paid = ImmutableArray.CreateBuilder<PaidObjectCost>();
        foreach (var _ in PayParts(cost, plan, context, paid)) { }
        return receipt with { PaidObjects = paid.ToImmutable() };
    }

    internal static async ValueTask<PaymentReceipt> PayActivatedAsync(
        TotalCost cost, PaymentPlan plan, PaymentContext context, ProducedMana mana, CancellationToken ct)
    {
        var receipt = SpendMana(cost, plan, context, mana);
        if (!receipt.Paid) return receipt;
        var triggers = context.Payer.Game?.Services.Triggers;
        if (triggers is not null) await triggers.DrainReturnsAsync(ct: ct).ConfigureAwait(false);
        var paid = ImmutableArray.CreateBuilder<PaidObjectCost>();
        foreach (var _ in PayParts(cost, plan, context, paid))
            if (triggers is not null) await triggers.DrainReturnsAsync(ct: ct).ConfigureAwait(false);
        return receipt with { PaidObjects = paid.ToImmutable() };
    }

    private static PaymentReceipt SpendMana(
        TotalCost cost, PaymentPlan plan, PaymentContext context, ProducedMana mana)
    {
        var payer = context.Payer;
        if (Unpayable(cost, payer, paying: true) is { } why)
            return Failed(why, new PaymentCheck(null, why), mana);

        if (!Rules.LifePayment.CanPay(payer, 2 * plan.LifePips.Count))
            return Failed(ManaFailure(cost), PaymentCheck.Valid, mana);

        // CR 106.6 — the units the plan names are spent, and each one's rider
        // happens for the spell they paid for.
        var named = plan.Units.ToList();
        var spent = payer.SpendUnits(named, cost.Spend.Spell?.Card)
            ? named
            : payer.SpendFor(cost.MatchWith(plan.LifePips).ForPaymentBy(payer), cost.Spend);
        if (spent is null) return Failed(ManaFailure(cost), PaymentCheck.Valid, mana);
        return new PaymentReceipt(true, null, PaymentCheck.Valid, spent, mana.Produced) { Mana = mana };
    }

    // Each part is one event. A sacrifice cost that moves several objects
    // together closes its own simultaneous scope before yielding.
    private static IEnumerable<bool> PayParts(TotalCost cost, PaymentPlan plan, PaymentContext context,
        ImmutableArray<PaidObjectCost>.Builder paid)
    {
        var payer = context.Payer;
        // CR 107.4f, 119.4 — 2 life for each Phyrexian symbol not paid with mana.
        if (plan.LifePips.Count > 0)
        {
            Primitives.Fx.PayLife(payer, 2 * plan.LifePips.Count, context.Bus);
            yield return true;
        }

        // CR 602.2b, 601.2h — the parts of a cost that is no spell's.
        // CR 601.2h: a permanent may tap and then leave for another cost.
        int[]? order = cost.Spend.HasTapChoices && cost.Parts.Length > 1
            ? Enumerable.Range(0, cost.Parts.Length).OrderBy(i => cost.Parts[i] is ITapChoiceCost ? 0 : 1).ToArray() : null;
        for (int position = 0; position < cost.Parts.Length; ++position)
        {
            var index = order?[position] ?? position;
            var part = cost.Parts[index];
            ApplyNomination(part, index);
            // CR 701.21 — a cost that announces itself (a sacrifice, life
            // paid) does so on the game's bus.
            if (part is IBusAwareCost announced && context.Bus is { } bus) announced.Pay(payer, bus);
            else part.Pay(payer);
            RememberObjects(part, index);
            yield return true;
        }

        foreach (var (component, index) in cost.Additional.Select((c, i) => (c, i)).OrderBy(part => part.c switch
            {
                ITapChoiceCost or OneOfAdditionalCost { ChosenCost: ITapChoiceCost } => 0,
                IRemovesPermanentCost => 2,
                _ => 1,
            }))
        {
            var chosen = component is OneOfAdditionalCost { ChosenCost: { } option } ? option : component;
            CostWithSource.Bind(chosen, cost.Spell);
            ApplyNomination(chosen, cost.Parts.Length + index);
            if (!component.Pay(payer))
                throw new InvalidOperationException($"Failed to pay additional cost: {component.Description}");
            RememberObjects(chosen, cost.Parts.Length + index);
            yield return true;
        }

        // CR 118.9, 601.2h — the alternative cost's own payment (a pitched
        // card, a sacrificed creature, life, energy): a cost, paid as the
        // spell is cast.
        if (cost.Spell is { } spell && cost.Alternative is { } alternative)
        {
            ApplyNomination(alternative, cost.Parts.Length + cost.Additional.Length);
            alternative.PayAtCast(spell, payer);
            RememberObjects(alternative, cost.Parts.Length + cost.Additional.Length);
            yield return true;
        }

        void ApplyNomination(object part, int index)
        {
            if (cost.Spend.ObjectNominations?.GetValueOrDefault(index) is { } nomination)
            {
                if (!nomination.IsCurrent) throw new InvalidOperationException("An object chosen to pay has changed zones (CR 400.7).");
                var entry = cost.Spend.ObjectCosts!.First(e => e.Index == index);
                var live = entry.Read(payer).Part!;
                if (!nomination.Objects.All(live.Eligible.Contains) || !live.Allows(payer, nomination.Objects))
                    throw new InvalidOperationException($"Cannot pay {live.Text}: a chosen object is no longer eligible (CR 601.2h).");
                ObjectPayment.Choose(part, nomination.Objects);
            }
        }

        void RememberObjects(object part, int index)
        {
            if (part is IObjectSelectionCost selected && !selected.PaidObjects.IsDefaultOrEmpty)
                paid.Add(new(index, selected.Selection.Action, selected.PaidObjects));
        }
    }

    private static PaymentReceipt Failed(string why, PaymentCheck check, ProducedMana mana) =>
        new(false, why, check, Array.Empty<ManaUnit>(), mana.Produced) { Mana = mana };

    /// <summary>CR 601.2g, 605.3a — activate each ability of <paramref name="uses"/>
    /// in order, stopping at one that is refused.</summary>
    private static async Task<bool> ActivateAsync(TotalCost cost, PaymentPlan plan, List<(ICard Source, IManaAbility Ability)> uses,
        PaymentContext context, ProducedMana mana, GameContext? view, CancellationToken ct)
    {
        var search = context.Search;
        for (int i = 0; i < uses.Count; i++)
        {
            var ability = uses[i].Ability;
            if (context.Decisions is { } decisions && view is not null)
            {
                ImmutableArray<ManaAbilityUse> rest = default;
                // CR 605.3a, 400.7: after a mana ability resolves, even the next
                // source may have left. Validate the suffix before offering any of its objects.
                if (i > 0)
                {
                    rest = RemainingUses(i);
                    var remaining = PlanWith(cost, context, rest, plan.LifePips);
                    if (ManaProblem(cost, remaining, context, out var live) is not null) return false;
                    ability = live[0].Ability;
                }
                if (ManaPaymentState.CardChoiceOf(ability, context.Payer) is { } part)
                {
                    if (rest.IsDefault) rest = RemainingUses(i);
                    var chosen = await ChooseManaObjectsAsync(cost, context, rest, plan.LifePips, part, decisions, view, ct)
                        .ConfigureAwait(false);
                    rest = rest.SetItem(0, rest[0] with { CostObjects = chosen });
                    var suffix = PlanWith(cost, context, rest, plan.LifePips);
                    if (ManaProblem(cost, suffix, context, out var live) is not null) return false;
                    ability = live[0].Ability;
                }
            }
            // #3949 — an ability that costs mana was judged before the mana for
            // it was made; if it still cannot be activated, the payment fails.
            if ((ability.ExtraCost?.Mana is not null && !ManaPaymentResolver.SafeCanActivate(ability))
                || !await mana.ActivateAsync(ability, search, view, ct).ConfigureAwait(false))
                return false;
        }
        return true;

        ImmutableArray<ManaAbilityUse> RemainingUses(int start) =>
            plan.Activations.Skip(start).Select(use => use with { CostObjects = null }).ToImmutableArray();
    }

    /// <summary>
    /// Pay <paramref name="cost"/> from the floating mana alone: no mana
    /// ability is activated and the units are the default choice. For a cost
    /// whose mana is made before it is paid (a mana ability's own cost,
    /// CR 605.3a) and for a cost with no mana (a sacrifice, a discard).
    /// </summary>
    public static PaymentReceipt PayFromPool(TotalCost cost, PaymentContext context) => PayFromPool(cost, context, null);

    /// <summary><see cref="PayFromPool(TotalCost, PaymentContext)"/> while something resolves: what
    /// the payment returns (CR 610.3) is back before the next instruction.</summary>
    internal static ValueTask<PaymentReceipt> PayFromPoolAsync(TotalCost cost, PaymentContext context, CancellationToken ct)
    {
        var plan = PlanWith(cost, context, []);
        var check = Validate(cost, plan, context);
        return check.IsValid ? ExecuteAsync(cost, plan, context, ct: ct)
            : new(Failed(ManaFailure(cost), check, ProducedMana.None));
    }

    internal static PaymentReceipt PayFromPool(TotalCost cost, PaymentContext context, IReadOnlyList<ManaUnit>? units)
    {
        var plan = units is null ? PlanWith(cost, context, [])
            : new PaymentPlan([], Assign(units, cost.Match.ForPaymentBy(context.Payer)) ?? [], []);
        var check = Validate(cost, plan, context);
        return check.IsValid ? PayActivated(cost, plan, context, ProducedMana.None)
            : Failed(ManaFailure(cost), check, ProducedMana.None);
    }

    /// <summary>
    /// CR 601.2g, 602.2b — how a cost that is no spell's is paid: from the
    /// floating mana when it pays and it has no Phyrexian symbol (no prompt), else the player's answer to the
    /// payment prompt, naming <paramref name="source"/>. Nothing is paid here.
    /// Null when the player cancelled. When a part of the cost or the mana
    /// cannot be paid at all there is no prompt with no answer: the plan
    /// returned is refused by <see cref="ExecuteAsync"/>.
    /// </summary>
    public static async Task<PaymentPlan?> ChooseAsync(TotalCost cost, PaymentContext context, ICard? source,
        IDecisions decisions, GameContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(context);
        // CR 107.4f, 601.2b, 602.2b — a Phyrexian symbol is announced, as mana
        // or 2 life: the player is asked even when the floating mana pays it.
        if (UnpayablePart(cost, context.Payer) is not null || cost.ManaToPay.PhyrexianPips.Count == 0
            && context.Payer.SpendablePool(cost.Spend).CanPay(cost.Match.ForPaymentBy(context.Payer)))
            return PlanWith(cost, context, []);
        var request = new PaymentRequest(cost, context, source);
        // A source the engine does not propose (one whose cost sacrifices,
        // #3683) still counts: the player names it at the prompt.
        if (!request.AutoPayAvailable && cost.ManaToPay.PhyrexianPips.Count == 0 && !IsPayable(cost, context))
            return PaymentPlan.Empty;
        return await AskAsync(request, decisions, ctx, ct).ConfigureAwait(false);
    }

    internal static async Task<TotalCost> ChooseObjectPartsAsync(TotalCost cost, PaymentContext context,
        object? source, IDecisions decisions, GameContext game, CancellationToken ct)
    {
        if (cost.Spend.ObjectCosts is not { } parts) return cost;
        var payer = context.Payer;
        var entries = parts.Select(entry => entry.Read(payer)).ToArray();
        var nominations = cost.Spend.ObjectNominations is { } existing
            ? new Dictionary<int, ObjectPayment.Nomination>(existing) : [];
        var spend = cost.Spend with { ObjectNominations = nominations };
        cost = cost.WithSpend(spend);
        bool Unavailable(ICard card) => spend.Taken?.Contains(card) == true;
        bool UnavailableToTap(ICard card) => spend.Tapped?.Contains(card) == true;
        // An any-number discard can use every free card once the required slots are filled.
        IEnumerable<ObjectPayment.Entry> ordered = entries.Length > 1 && entries.Any(e => e.Cost is DiscardXCardsAdditionalCost)
            ? entries.OrderBy(e => e.Cost is DiscardXCardsAdditionalCost) : entries;
        foreach (var entry in ordered)
        {
            if (nominations.ContainsKey(entry.Index) || entry.Part is not { } part) continue;
            List<ICard> chosen = [];
            var eligible = part.Eligible.Where(card => part.Cost is ITapChoiceCost
                ? !UnavailableToTap(card) : !Unavailable(card)).ToArray();
            if (part.Cost is DiscardXCardsAdditionalCost variable)
            {
                var free = ObjectPayment.Options(payer, entries, entry, chosen, eligible, Unavailable, UnavailableToTap, nominations);
                if (free.Count > 0 && part.ExactCount != 0)
                    chosen.AddRange((await decisions.Ask(DeclarativeChoice.Of(payer, game,
                        variable.Request(free, part.ExactCount)), ct).ConfigureAwait(false)).Cast<ICard>());
                if (chosen.Distinct().Count() != chosen.Count || chosen.Any(card => !free.Contains(card)))
                    throw new InvalidOperationException($"Cannot pay {part.Text} (CR 118.3).");
            }
            else if (entries.Length == 1 && part.Selection is not { HasGroupConditions: true })
            {
                IReadOnlyList<ICard> picks;
                if (part.Cost is ITapChoiceCost tap)
                    picks = await Primitives.TapChoice.PickAsync(tap, payer, decisions, game,
                        eligible.Cast<Permanent>().ToArray(), ct).ConfigureAwait(false) ?? [];
                else if (part.Selection is { } selection)
                    picks = await selection.ChooseFilteredObjectsAsync(payer, decisions, game, part.Text,
                        eligible.Cast<Card>().ToArray(), ct, source).ConfigureAwait(false);
                else
                    picks = await part.AskAsync(payer, decisions, game, eligible,
                        source, mayFinish: false, ct, part.Count).ConfigureAwait(false);
                chosen.AddRange(picks);
            }
            else
            {
                while (chosen.Count < part.Maximum)
                {
                    var mayFinish = part.Allows(payer, chosen);
                    var options = ObjectPayment.Options(payer, entries, entry, chosen, eligible,
                        Unavailable, UnavailableToTap, nominations);
                    if (options.Count == 0) break;
                    var pick = await part.AskAsync(payer, decisions, game, options, source, mayFinish, ct).ConfigureAwait(false);
                    if (mayFinish && pick.Count == 0) break;
                    chosen.Add(pick.Single());
                }
            }
            if (!part.Allows(payer, chosen))
                throw new InvalidOperationException($"Cannot pay {part.Text} (CR 118.3).");
            nominations[entry.Index] = new(chosen, Complete: true);
            part.Choose(chosen);
        }
        return cost;
    }

    internal static async Task ChooseManaAbilityCostAsync(IManaAbility ability, Player payer, IDecisions decisions,
        GameContext game, CancellationToken ct)
    {
        if (ManaPaymentState.CardChoiceOf(ability, payer)?.Cost is not ICost selected) return;
        await ChooseObjectPartsAsync(TotalCost.Of([selected], payer, ManaSpendContext.ForAbilityCost(ability.Source as ICard)),
            PaymentContext.For(payer), ability.Source, decisions, game, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <see cref="ChooseAsync"/> then <see cref="ExecuteAsync"/>. Null when the
    /// player cancelled: nothing is paid.
    /// </summary>
    public static async Task<PaymentReceipt?> PayAsync(TotalCost cost, PaymentContext context, ICard? source,
        IDecisions decisions, GameContext ctx, CancellationToken ct = default) =>
        await ChooseAsync(cost, context, source, decisions, ctx, ct).ConfigureAwait(false) is { } plan
            ? await ExecuteAsync(cost, plan, context, ctx, ct).ConfigureAwait(false)
            : null;

    /// <summary>
    /// CR 601.2h — pay <paramref name="cost"/>, a part of a cost paid with no
    /// prompt of its own (escalate's extra mana, a cost increase on a free
    /// cast): as the engine proposes (the floating mana, else selected
    /// sources); when it has no proposal (only a source that is sacrificed
    /// can pay, a Treasure, #3683), the player is asked as for any cost. Null
    /// when it is not paid.
    /// </summary>
    public static async Task<PaymentReceipt?> PayAsProposedAsync(TotalCost cost, PaymentContext context, ICard? source,
        IDecisions decisions, GameContext ctx, CancellationToken ct = default)
    {
        var plan = Propose(cost, context)
            ?? await AskAsync(new PaymentRequest(cost, context, source), decisions, ctx, ct).ConfigureAwait(false);
        if (plan is null) return null;
        var receipt = await ExecuteAsync(cost, plan, context, ctx, ct).ConfigureAwait(false);
        return receipt.Paid ? receipt : null;
    }

    /// <summary>
    /// The plan the engine would pay <paramref name="cost"/> with: the
    /// floating mana when it pays, else the fewest untapped sources, none
    /// whose mana ability sacrifices or discards or costs the last life (the
    /// player names those), a rider that affects the spell preferred
    /// (CR 106.6), and each Phyrexian symbol paid with mana when the sources
    /// can and with life otherwise. Null when the engine will not choose: the
    /// player makes their own plan, or the cost cannot be paid.
    /// </summary>
    public static PaymentPlan? Propose(TotalCost cost, PaymentContext context) =>
        TryPlan(cost, context, SourceChoice.Empty, out var plan) ? plan : null;

    /// <summary>
    /// The plan a list of sources stands for: each makes the mana the cost
    /// needs of it and the units are the default choice
    /// (<see cref="ManaUnitSelection"/>). How an answer that names only its
    /// sources is read (a bot's, an older client's, a recorded game's). No
    /// source named: the engine selects them, for the life named.
    /// <para>When those sources cannot pay, the plan returned names them and
    /// assigns nothing, so <see cref="Validate"/> refuses it.</para>
    /// </summary>
    /// <param name="phyrexianLife">The colours of the Phyrexian symbols paid
    /// with life; null: left to the payment (fewest life, never the last).</param>
    public static PaymentPlan PlanFrom(TotalCost cost, PaymentContext context, IReadOnlyList<ICard> sources,
        IReadOnlyList<ManaColor>? phyrexianLife = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        TryPlan(cost, context, new SourceChoice(sources) { PhyrexianLife = phyrexianLife }, out var plan);
        return plan;
    }

    /// <summary>
    /// The plan that activates exactly <paramref name="activations"/> and
    /// spends the default choice of units (<see cref="ManaUnitSelection"/>):
    /// for a player who chose each source's ability and left the units to the
    /// engine. When that does not pay, the plan returned assigns nothing, so
    /// <see cref="Validate"/> refuses it.
    /// </summary>
    public static PaymentPlan PlanWith(TotalCost cost, PaymentContext context, IReadOnlyList<ManaAbilityUse> activations,
        IReadOnlyList<ManaColor>? phyrexianLife = null)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(activations);
        var life = phyrexianLife ?? Array.Empty<ManaColor>();
        var plan = new PaymentPlan(activations.ToImmutableArray(), [],
            life.Select(c => (NonManaChoice)new PhyrexianLife(c)).ToImmutableArray());
        var abilities = new List<IManaAbility>(activations.Count);
        foreach (var use in activations)
        {
            if (Find(context.Payer, use.Source) is not { } source) return plan;
            var options = AbilitiesOf(source, context.Layers);
            if (use.Ability < 0 || use.Ability >= options.Count) return plan;
            abilities.Add(options[use.Ability]);
        }
        var match = cost.MatchWith(life).ForPaymentBy(context.Payer);
        return PickProjection(context.Payer, abilities, activations, cost.Spend, cost.Match.MaximumManaPayment, 2 * life.Count,
            pool => ManaUnitSelection.Select(pool, match, cost.Spend) is { } units
                ? Assign(units, match) : null) is { } selected
            ? plan with { Assignments = selected.Result, Activations = selected.Abilities.Select((a, i) => activations[i] with
                { Output = activations[i].Output ?? (a as ProjectedManaAbility)?.ChoiceIndex,
                    ActivationPayment = (a as ProjectedManaAbility)?.ActivationPayment,
                    CostObjects = (a as ProjectedManaAbility)?.CostObjects }).ToImmutableArray() }
            : plan;
    }

    /// <summary>
    /// CR 605.3a — every mana ability the payer could activate for
    /// <paramref name="cost"/> now, with the units it says it makes: what a
    /// player chooses between when they make their own plan.
    /// </summary>
    public static IReadOnlyList<ManaAbilityOffer> Offers(TotalCost cost, PaymentContext context)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(context);
        var spend = cost.Spend.ReadEligibility(context.Payer);
        var resources = spend.ObjectCosts is null ? null : ManaPaymentState.Start(context.Payer);
        var offers = new List<ManaAbilityOffer>();
        foreach (var card in ManaSources(context.Payer))
        {
            if (ReferenceEquals(card, context.Exclude)) continue;
            var abilities = AbilitiesOf(card, context.Layers);
            for (var i = 0; i < abilities.Count; i++)
            {
                var ability = abilities[i];
                if (spend.Withholds(ability) || !ManaPaymentResolver.CouldActivate(ability)) continue;
                foreach (var output in ProjectedManaAbility.For(ability, spend: null, demand: cost.Match.MaximumManaPayment))
                {
                    // A mana filter may first need a feeder. The ordered source
                    // planner checks it once its activation mana is available.
                    if (resources is not null && ability.ExtraCost?.Mana is not { IsZero: false }
                        && !resources.Advance(output, spend).Any(step => step.After.CanFinish(spend))) continue;
                    offers.Add(new ManaAbilityOffer(card, ManaAbilityUse.Of(card, i) with
                        { Output = (output as ProjectedManaAbility)?.ChoiceIndex }, output,
                        ProjectedManaAbility.UnitsOf(output)));
                }
            }
        }
        return offers;
    }

    /// <summary>
    /// CR 118.3, 601.2g, 605.3a — whether <paramref name="cost"/> can be paid:
    /// each of its <see cref="TotalCost.Parts"/>, and its mana from the
    /// floating pool and any of the payer's untapped sources, one whose cost
    /// sacrifices among them.
    /// </summary>
    public static bool IsPayable(TotalCost cost, PaymentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return IsPayable(cost, context, new ManaAvailability(context), subject: null);
    }

    /// <summary><see cref="IsPayable(TotalCost, PaymentContext)"/> against mana
    /// already read: a priority's offer asks about many costs on one board.</summary>
    internal static bool IsPayable(TotalCost cost, PaymentContext context, ManaAvailability mana, ICard? subject)
    {
        ArgumentNullException.ThrowIfNull(cost);
        return UnpayablePart(cost, context.Payer, checkReservations: false) is null
            && mana.CanPayWithAnySource(cost.Match, cost.Spend, cost.Spell ?? subject,
                context.Exclude);
    }

    /// <summary>
    /// CR 601.2g-h — ask through <paramref name="decisions"/> how <paramref name="request"/>
    /// is paid, and return the plan: the engine's proposal when the answer
    /// returns it, else the player's own. A source whose mana ability
    /// sacrifices a permanent of the player's choice (Phyrexian Tower) is
    /// asked for it here, before anything is activated. Null when the player
    /// cancelled, at either prompt; nothing is paid (CR 732.1).
    /// </summary>
    public static Task<PaymentPlan?> AskAsync(PaymentRequest request, IDecisions decisions, GameContext ctx,
        CancellationToken ct = default) => AskAsync(request, decisions, ctx, sacrificed: null, ct);

    /// <summary>As <see cref="AskAsync(PaymentRequest, IDecisions, GameContext, CancellationToken)"/>,
    /// adding to <paramref name="sacrificed"/> the permanents chosen for the
    /// plan's mana abilities to sacrifice.</summary>
    internal static async Task<PaymentPlan?> AskAsync(PaymentRequest request, IDecisions decisions, GameContext ctx,
        ICollection<ICard>? sacrificed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(decisions);
        var answer = await decisions.Ask(new Pay(
            request.Context.Payer,
            new DecisionContext(DecisionReason.Mana) { View = ctx, Source = request.Source },
            request), ct).ConfigureAwait(false);
        if (answer.IsCancelled) return null;
        var plan = answer.Plan ?? request.Proposal ?? PaymentPlan.Empty;
        if (request.Context.Decisions is not null) return plan;
        try { return await ChooseSacrificesAsync(request, plan, decisions, ctx, sacrificed, ct).ConfigureAwait(false); }
        catch (CastCancelledException) { return null; }
    }

    /// <summary>
    /// CR 601.2h / 602.2b / 605.3a — the plan names mana abilities that
    /// sacrifice a permanent the payer chooses (Phyrexian Tower, Phyrexian
    /// Altar, Gilded Goose): ask which, through the shared sacrifice choice,
    /// before any is activated. Cancel throws
    /// <see cref="CastCancelledException"/> with nothing paid (CR 732.1).
    /// </summary>
    public static Task<PaymentPlan> ChooseSacrificesAsync(PaymentRequest request, PaymentPlan plan, IDecisions decisions,
        GameContext ctx, CancellationToken ct = default) =>
        ChooseSacrificesAsync(request, plan, decisions, ctx, sacrificed: null, ct);

    private static async Task<PaymentPlan> ChooseSacrificesAsync(PaymentRequest request, PaymentPlan plan, IDecisions decisions,
        GameContext ctx, ICollection<ICard>? sacrificed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Activations.IsEmpty || ManaProblem(request.Cost, plan, request.Context, out var uses) is not null)
            return plan;
        var payer = request.Context.Payer;
        var activations = plan.Activations;
        for (int i = 0; i < uses.Count; ++i)
        {
            if (ManaPaymentState.CardChoiceOf(uses[i].Ability, payer) is not { } part) continue;
            var chosen = await ChooseManaObjectsAsync(request.Cost, request.Context, activations, plan.LifePips,
                part, decisions, ctx, ct, i).ConfigureAwait(false);
            activations = activations.SetItem(i, activations[i] with { CostObjects = chosen });
            foreach (var card in chosen) sacrificed?.Add(card);
        }
        return plan with { Activations = activations };
    }

    private static async Task<IReadOnlyList<ICard>> ChooseManaObjectsAsync(TotalCost cost, PaymentContext context,
        ImmutableArray<ManaAbilityUse> activations, IReadOnlyList<ManaColor> life, ObjectPayment.Part part,
        IDecisions decisions, GameContext game, CancellationToken ct, int index = 0)
    {
        var payer = context.Payer;
        var abilities = activations.Select(use => AbilitiesOf(Find(payer, use.Source)!, context.Layers)[use.Ability]).ToArray();
        var prefix = new List<ICard>();
        var match = cost.MatchWith(life).ForPaymentBy(payer);
        while (prefix.Count < part.Maximum)
        {
            var available = new HashSet<ICard>();
            var finish = false;
            var trial = activations.SetItem(index, activations[index] with { CostObjects = null, CostObjectPrefix = prefix });
            PickProjection(payer, abilities, trial, cost.Spend, cost.Match.MaximumManaPayment, 2 * life.Count,
                pool => ManaUnitSelection.Select(pool, match, cost.Spend) is not null ? (bool?)true : null,
                steps =>
                {
                    var objects = (steps[index] as ProjectedManaAbility)?.CostObjects ?? [];
                    if (objects.Count == prefix.Count) finish = true;
                    if (part.Selection is { HasSlotFilters: true })
                    {
                        if (objects.Count > prefix.Count) available.Add(objects[prefix.Count]);
                    }
                    else foreach (var card in objects.Skip(prefix.Count)) available.Add(card);
                    return available.Count + prefix.Count == part.Eligible.Count
                        && (finish || !part.Allows(payer, prefix));
                });
            if (available.Count == 0)
            {
                if (finish) break;
                throw new InvalidOperationException($"Cannot pay {part.Text} (CR 605.3).");
            }
            var picks = await part.AskAsync(payer, decisions, game, part.Eligible.Where(available.Contains).ToArray(),
                abilities[index].Source, finish, ct).ConfigureAwait(false);
            if (picks.Count == 0 && finish) break;
            prefix.Add(picks.Single());
        }
        return prefix;
    }

    // ------------------------------------------------------------------
    // Validation
    // ------------------------------------------------------------------

    /// <summary>Why the mana of <paramref name="plan"/> does not pay; null
    /// when it does. <paramref name="uses"/> is each activation resolved, in
    /// the plan's order.</summary>
    private static ManaPaymentProblem? ManaProblem(TotalCost cost, PaymentPlan plan, PaymentContext context,
        out List<(ICard Source, IManaAbility Ability)> uses)
    {
        return ManaProblem(cost, plan, context, out uses, out _);
    }

    private static ManaPaymentProblem? ManaProblem(TotalCost cost, PaymentPlan plan, PaymentContext context,
        out List<(ICard Source, IManaAbility Ability)> uses, out ManaPaymentState? after)
    {
        after = null;
        var payer = context.Payer;
        uses = new List<(ICard, IManaAbility)>(plan.Activations.Length);

        // CR 107.4f / 119.4 — the Phyrexian symbols paid with life are symbols
        // of this cost, and the payer can pay that life.
        var life = plan.LifePips;
        if (life.Count > 0)
        {
            if (cost.ManaToPay.PhyrexianPips.Count == 0 || !cost.ManaToPay.HasPhyrexianPips(life))
                return new(ManaPaymentProblemKind.LifeNotPayable, Array.Empty<ICard>(),
                    $"{cost.ManaToPay.ToBraceString()} for {cost.What} does not have those Phyrexian pips to pay with life (CR 107.4f).");
            if (!Rules.LifePayment.CanPay(payer, 2 * life.Count))
                return new(ManaPaymentProblemKind.LifeNotPayable, Array.Empty<ICard>(),
                    $"You cannot pay {2 * life.Count} life with {payer.LifeTotal} life (CR 119.4).");
        }

        // CR 605.3a — each ability named is one the payer can activate now.
        foreach (var use in plan.Activations)
        {
            if (Find(payer, use.Source) is not { } source)
                return new(ManaPaymentProblemKind.SourceCannotPay, Array.Empty<ICard>(),
                    $"A source named to pay for {cost.What} is not yours to tap for mana (CR 605.3a).");
            if (context.Exclude is { } exclude && ReferenceEquals(source, exclude))
                return new(ManaPaymentProblemKind.SourceSpentByCost, new[] { source },
                    $"{source.Name} is tapped or sacrificed by {cost.What}'s own cost, so it cannot also pay its mana (CR 602.2b).");
            var abilities = AbilitiesOf(source, context.Layers);
            if (abilities.Count == 0)
                return new(ManaPaymentProblemKind.SourceCannotPay, new[] { source }, $"{source.Name} has no mana ability.");
            if (use.Ability < 0 || use.Ability >= abilities.Count)
                return new(ManaPaymentProblemKind.SourceCannotPay, new[] { source }, $"{source.Name} has no such mana ability.");
            var ability = abilities[use.Ability];
            if (cost.Spend.Withholds(ability))
                return new(ManaPaymentProblemKind.SourceSpentByCost, new[] { source },
                    $"{source.Name} is used by another cost of {cost.What}, so it cannot also pay its mana (CR 601.2h).");
            if (!ManaPaymentResolver.CouldActivateInSequence(ability))
                return new(ManaPaymentProblemKind.SourceCannotPay, new[] { source },
                    $"{source.Name}'s mana ability cannot be activated now (CR 605.3a).");
            uses.Add((source, ability));
        }

        var named = uses.Select(u => u.Source).ToList();
        ManaPaymentProblem DoNotPay() => new(ManaPaymentProblemKind.SourcesDoNotPay, named,
            $"That does not pay all of {cost.ManaToPay.ToBraceString()} for {cost.What} (CR 601.2h).");

        // The pool once the abilities have made their mana, each one's own
        // mana cost paid from what was made before it (#3949).
        var units = plan.Units.ToList();
        var selected = PickProjection(payer, uses.Select(u => u.Ability).ToList(), plan.Activations, cost.Spend,
            cost.Match.MaximumManaPayment, 2 * life.Count,
            pool => pool.Remove(units).Total == pool.Total - units.Count ? (bool?)true : null);
        if (selected is null)
        {
            if (uses.Where(u => u.Ability.TapsAsCost).GroupBy(u => u.Source).FirstOrDefault(g => g.Count() > 1) is { } repeated)
                return new(ManaPaymentProblemKind.SourceCannotPay, [repeated.Key],
                    $"{repeated.Key.Name} is named twice with a tap cost (CR 605.3a).");
            return new(ManaPaymentProblemKind.SourcesDoNotPay, named,
                $"That payment for {cost.What} spends resources or mana you would not have (CR 601.2g-h).");
        }
        for (var i = 0; i < uses.Count; i++)
            uses[i] = (uses[i].Source, selected.Value.Abilities[i]);

        foreach (var assignment in plan.Assignments)
        {
            if (!assignment.Unit.CanSpendOn(cost.Spend))
                return new(ManaPaymentProblemKind.RestrictedMana, named,
                    $"Mana that can be spent only {assignment.Unit.Restriction?.Description ?? "another way"} cannot pay for {cost.What} (CR 106.6).");
            if (!assignment.Pays.IsPaidBy(assignment.Unit)) return DoNotPay();
        }

        // CR 107.4e — the symbols paid are one way to pay the cost's.
        var paid = SymbolCounts(plan.Assignments.Select(a => a.Pays));
        foreach (var plain in cost.MatchWith(life).ForPaymentBy(payer).HybridResolutions())
        {
            if (paid.SequenceEqual(SymbolCounts(plain)))
            {
                after = selected.Value.After;
                return null;
            }
        }
        return DoNotPay();
    }

    /// <summary>Why a component of <paramref name="cost"/> that is not mana
    /// cannot be paid; null when each can (CR 601.2h).</summary>
    private static string? Unpayable(TotalCost cost, Player payer, bool paying = false)
    {
        if (cost.Spell is { } spell && cost.Alternative is { } alternative
            && (paying || !ObjectPayment.ConsumesObjects(alternative)) && !alternative.CanPayAtCast(spell, payer))
            return $"Cannot cast {spell.Name}: {alternative.Description} can no longer be paid (CR 601.2h).";
        foreach (var component in cost.Additional)
        {
            if (!ObjectPayment.ConsumesObjects(component) && !component.CanPay(payer)) return $"Cannot pay additional cost: {component.Description}";
        }
        return UnpayablePart(cost, payer);
    }

    /// <summary>Why one of the <see cref="TotalCost.Parts"/> cannot be paid;
    /// null when each can (CR 118.3).</summary>
    private static string? UnpayablePart(TotalCost cost, Player payer, bool checkReservations = true)
    {
        if (checkReservations && cost.Spend.HasReservations && !ManaPaymentState.Start(payer).CanFinish(cost.Spend))
            return "The costs cannot all be paid with the available objects and life (CR 118.3).";
        foreach (var part in cost.Parts)
        {
            if (ObjectPayment.ConsumesObjects(part)) continue;
            if (!part.CanPay(payer)) return $"Cannot pay cost: {part.Description}";
        }
        return null;
    }

    private static string ManaFailure(TotalCost cost) =>
        $"Cannot {(cost.Spell is null ? "pay for" : "cast")} {cost.What}: mana payment failed (CR 601.2h).";

    // ------------------------------------------------------------------
    // Making a plan
    // ------------------------------------------------------------------

    /// <summary>The plan <paramref name="choice"/> stands for. False, with a
    /// plan that names the sources and assigns nothing, when it cannot pay.</summary>
    private static bool TryPlan(TotalCost cost, PaymentContext context, SourceChoice choice, out PaymentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(context);
        var payer = context.Payer;
        var search = context.Search;
        var life = (choice.PhyrexianLife ?? Array.Empty<ManaColor>()).Select(c => (NonManaChoice)new PhyrexianLife(c));
        plan = new PaymentPlan(
            choice.Sources.Select(s => new ManaAbilityUse(RefOf(s), 0)).ToImmutableArray(), [], life.ToImmutableArray());

        // No source named: the floating mana when it pays, else the sources
        // the search selects (CR 601.2g).
        if (choice.Sources.Count == 0 && !payer.SpendablePool(cost.Spend).CanPay(cost.Match.ForPaymentBy(context.Payer)))
        {
            if (search.TryAutoSelectSources(payer, cost.Match, choice, out var selected, context.Exclude, cost.Spend))
                choice = selected;
        }

        List<IManaAbility>? abilities;
        IReadOnlyList<ManaColor> lifePips;
        ManaCost match;
        try { abilities = search.PlanFor(payer, cost.ManaToPay, choice, cost.Spend, cost.SpendAsAnyColor, out lifePips, out match); }
        catch (InvalidOperationException) { return false; } // a named source has no mana ability
        if (abilities is null) return false;
        if (PoolAfter(payer, abilities) is not { } pool) return false;
        if (ManaUnitSelection.Select(pool, match, cost.Spend) is not { } units) return false;
        if (Assign(units, match) is not { } assignments) return false;

        plan = new PaymentPlan(
            abilities.Select(a => UseOf(a, context.Layers)).ToImmutableArray(),
            assignments,
            lifePips.Select(c => (NonManaChoice)new PhyrexianLife(c)).ToImmutableArray());
        return true;
    }

    /// <summary>Each unit with the symbol of <paramref name="match"/> it
    /// pays: a coloured symbol while one of its colour is unpaid, {C} for
    /// colourless mana while one is, else generic. Null when the units pay no
    /// way of its hybrid symbols exactly.</summary>
    private static ImmutableArray<UnitAssignment>? Assign(IReadOnlyList<ManaUnit> units, ManaCost match)
    {
        var have = ManaPool.CountOf(units);
        foreach (var plain in match.HybridResolutions())
        {
            if (units.Count != plain.TotalValue || !have.CanPay(plain)) continue;
            var need = new Dictionary<ManaColor, int>
            {
                [ManaColor.White] = plain.White, [ManaColor.Blue] = plain.Blue, [ManaColor.Black] = plain.Black,
                [ManaColor.Red] = plain.Red, [ManaColor.Green] = plain.Green, [ManaColor.Colorless] = plain.Colorless,
            };
            var pays = new CostSymbol?[units.Count];
            // Coloured and {C} symbols take mana that is not snow mana first,
            // which leaves the snow mana for {S} (CR 107.4h).
            foreach (var snow in new[] { false, true })
            {
                for (var i = 0; i < units.Count; i++)
                {
                    if (units[i].Snow != snow || need[units[i].Color] == 0) continue;
                    need[units[i].Color]--;
                    pays[i] = CostSymbol.Of(units[i].Color);
                }
            }
            var snowLeft = plain.Snow;
            for (var i = 0; i < units.Count && snowLeft > 0; i++)
            {
                if (pays[i] is not null || !units[i].Snow) continue;
                snowLeft--;
                pays[i] = CostSymbol.Snow;
            }
            return units.Select((unit, i) => new UnitAssignment(unit, pays[i] ?? CostSymbol.Generic)).ToImmutableArray();
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Shared
    // ------------------------------------------------------------------

    // Validation of an ordered manual plan and live payment use the same
    // transition. Units of one colour can have different restrictions and riders.
    internal static IEnumerable<(IManaAbility Step, ManaPool After)> ActivateFrom(ManaPool pool, IManaAbility ability,
        IReadOnlyList<ManaUnit>? named = null)
    {
        var makes = ProjectedManaAbility.UnitsOf(ability);
        if (ability.ExtraCost?.Mana is not { IsZero: false } price)
        {
            if (named is null or { Count: 0 }) yield return (ability, pool.Add(makes));
            yield break;
        }
        var spend = ManaSpendContext.ForAbilityCost(ability.Source as ICard);
        if (named != null)
        {
            var rest = pool.Remove(named);
            if (rest.Total == pool.Total - named.Count && named.All(u => u.CanSpendOn(spend)) && Assign(named, price.ForPaymentBy(ability.Controller)) != null)
                yield return (ProjectedManaAbility.Funded(ability, named), rest.Add(makes));
            yield break;
        }
        foreach (var paid in ManaUnitSelection.Payments(pool, price.ForPaymentBy(ability.Controller), spend))
            yield return (ProjectedManaAbility.Funded(ability, paid), pool.Remove(paid).Add(makes));
    }

    /// <summary>The pool once <paramref name="abilities"/> are activated in
    /// order, by what each says it makes: its own mana cost is paid from the
    /// mana that may pay an ability's cost (CR 106.4, 106.6), then its units
    /// are added. Null when one's cost cannot be paid.</summary>
    internal static ManaPool? PoolAfter(Player payer, IEnumerable<IManaAbility> abilities)
    {
        var pool = payer.ManaPool;
        foreach (var ability in abilities)
        {
            if (ability.ExtraCost?.Mana is { IsZero: false } own)
            {
                var paid = (ability as ProjectedManaAbility)?.ActivationPayment;
                if (paid is null || pool.Remove(paid).Total != pool.Total - paid.Count) return null;
                pool = pool.Remove(paid);
            }
            pool = pool.Add(ProjectedManaAbility.UnitsOf(ability));
        }
        return pool;
    }

    // CR 605.4a, 106.4 — an explicit choice also governs mana left in
    // the pool. Legacy plans with no choice infer it from the units spent.
    private static (IManaAbility[] Abilities, T Result, ManaPaymentState After)? PickProjection<T>(Player payer,
        IReadOnlyList<IManaAbility> abilities, IReadOnlyList<ManaAbilityUse> uses,
        ManaSpendContext? spend, int demand, int reservedLife, Func<ManaPool, T?> accept, Func<IManaAbility[], bool>? witness = null) where T : struct
    {
        if (spend is { ObjectCosts: not null } withObjects) spend = withObjects.ReadEligibility(payer);
        var options = abilities.Select((a, i) => ProjectedManaAbility.For(a, spend, uses[i].Output, includeFeeders: true, demand: demand)
            .ToArray()).ToArray();
        if (options.Any(o => o.Length == 0)) return null;
        var current = new IManaAbility[options.Length];
        return Pick(0, ManaPaymentState.Start(payer));

        (IManaAbility[], T, ManaPaymentState)? Pick(int depth, ManaPaymentState state)
        {
            if (depth == options.Length)
                return state.CanFinish(spend, reservedLife) && accept(state.Pool) is { } result
                    && (witness is null || witness(current)) ? (current, result, state) : null;
            foreach (var option in options[depth])
            foreach (var (step, after) in state.Advance(option, spend, uses[depth].ActivationPayment, uses[depth].CostObjects,
                         reservedLife: reservedLife, demand: demand, objectPrefix: uses[depth].CostObjectPrefix))
            {
                if (uses[depth].Choices is { Count: > 0 } choices
                    && (step is not ProjectedManaAbility projection || !projection.Bundle.Choices.SequenceEqual(choices))) continue;
                current[depth] = step;
                if (Pick(depth + 1, after) is { } found) return found;
            }
            return null;
        }
    }

    /// <summary>How many of each symbol: W, U, B, R, G, {C}, generic.</summary>
    private static int[] SymbolCounts(ManaCost plain) =>
    [
        plain.White, plain.Blue, plain.Black, plain.Red, plain.Green, plain.Colorless, plain.PlainGeneric, plain.Snow,
    ];

    private static int[] SymbolCounts(IEnumerable<CostSymbol> symbols)
    {
        var counts = new int[8];
        foreach (var symbol in symbols)
        {
            counts[symbol.Kind switch
            {
                CostSymbolKind.Generic => 6,
                CostSymbolKind.Snow => 7,
                CostSymbolKind.Colorless => 5,
                _ => symbol.Color switch
                {
                    ManaColor.White => 0, ManaColor.Blue => 1, ManaColor.Black => 2, ManaColor.Red => 3, _ => 4,
                },
            }]++;
        }
        return counts;
    }

    /// <summary>The mana abilities of <paramref name="source"/> as they are
    /// now (CR 305.6), in the order a <see cref="ManaAbilityUse"/> counts them.</summary>
    public static IReadOnlyList<IManaAbility> AbilitiesOf(ICard source, ContinuousEffectsService? layers)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source is Permanent permanent
            ? EffectiveManaAbilities.For(permanent, layers)
            : source.Abilities.OfType<IManaAbility>().ToList();
    }

    /// <summary>The use of <paramref name="ability"/> by its source.</summary>
    public static ManaAbilityUse UseOf(IManaAbility ability, ContinuousEffectsService? layers)
    {
        ArgumentNullException.ThrowIfNull(ability);
        var projected = ability as ProjectedManaAbility;
        if (projected is not null) ability = projected.Ability;
        if (ability.Source is not ICard source) return new ManaAbilityUse(default, 0);
        var abilities = AbilitiesOf(source, layers);
        for (var i = 0; i < abilities.Count; i++)
        {
            if (ReferenceEquals(Underlying(abilities[i]), Underlying(ability))) return Use(i);
        }
        // CR 305.6 — the ability a basic land type gives is built anew on each
        // read, so it is found by what it makes. Those follow the printed ones.
        for (var i = abilities.Count - 1; i >= 0; i--)
        {
            if (IsPlain(Underlying(abilities[i])) && IsPlain(Underlying(ability)) && abilities[i].ManaGenerated.Equals(ability.ManaGenerated))
                return Use(i);
        }
        return Use(0);

        ManaAbilityUse Use(int index) => new(RefOf(source), index) { Output = projected?.ChoiceIndex, Choices = projected?.Bundle.Choices, ActivationPayment = projected?.ActivationPayment, CostObjects = projected?.CostObjects };
    }

    private static IManaAbility Underlying(IManaAbility ability) =>
        ability is DampingSphereCappedManaAbility capped ? capped.Inner : ability;

    private static bool IsPlain(IManaAbility ability) =>
        ability is ManaAbility { ExtraCost: null, SpendRestriction: null };

    private static ObjectRef RefOf(ICard card) => card is Card concrete ? concrete.Ref : default;

    /// <summary>The payer's object <paramref name="reference"/> names: a
    /// permanent they control, or a card of theirs with a mana ability in
    /// another zone.</summary>
    internal static IEnumerable<ICard> ManaSources(Player payer) =>
        payer.Zones.Battlefield.GetCards().OfType<Permanent>().Cast<ICard>().Concat(payer.ManaPaymentPermissions);

    private static ICard? Find(Player payer, ObjectRef reference)
    {
        foreach (var card in ManaSources(payer))
        {
            if (card is Card c && c.Ref == reference) return card;
        }
        foreach (var card in payer.Zones.Hand.GetCards().Concat(payer.Zones.Graveyard.GetCards()))
        {
            if (card is Card c && c.Ref == reference) return card;
        }
        return null;
    }
}

/// <summary>A mana ability a payer could activate for a cost
/// (<see cref="Payment.Offers"/>).</summary>
/// <param name="Source">Its permanent.</param>
/// <param name="Use">How a plan names it.</param>
/// <param name="Ability">The ability.</param>
/// <param name="Makes">The units it says it makes (an ability whose amount is
/// known only when it is activated may make others).</param>
public sealed record ManaAbilityOffer(ICard Source, ManaAbilityUse Use, IManaAbility Ability, IReadOnlyList<ManaUnit> Makes);
