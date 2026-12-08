using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// The mana part of an activated ability's cost (CR 602.2b, 601.2g-h), and
/// how it is paid when the floating pool does not already cover it.
///
/// Casting pays from the pool and the player's untapped mana sources; an
/// activated ability's <see cref="ManaCostCost"/> used to be checked and paid
/// against the floating pool only, so a person with an empty pool was never
/// offered such an ability (#3692). The offer and the payment both use this
/// type, so an ability offered is one the payment can pay.
/// </summary>
public static class ActivationMana
{
    /// <summary>The ability's mana cost as <paramref name="payer"/> pays it
    /// (<see cref="ManaCostCost.CostFor"/>: a channel land's reduction for
    /// legendary creatures, #3717), or null when it has none or more than one
    /// mana cost component (left to the pool-only path).</summary>
    public static ManaCost? ManaPart(IEnumerable<ICost> costs, Player? payer, ICard? source = null)
    {
        var mana = costs.OfType<ManaCostCost>().ToList();
        if (mana.Count != 1) return null;
        // CR 609.4b — the same cost the payment reads under the ability's spend
        // context: offer, source selection and payment agree (#3916).
        var cost = mana[0].CostFor(payer, ManaSpendContext.ForAbilityCost(source));
        return cost.TotalValue > 0 ? cost : null;
    }

    /// <summary>The costs other than the mana cost.</summary>
    public static IReadOnlyList<ICost> NonMana(IEnumerable<ICost> costs)
        => costs.Where(c => c is not ManaCostCost).ToList();

    /// <summary>
    /// The ability's own source when its cost taps or sacrifices it: that
    /// permanent cannot also be tapped for mana to pay the same cost.
    /// </summary>
    public static ICard? SourceSpentByCost(IEnumerable<ICost> costs, ICard? source)
        => source is not null && costs.OfType<AdditionalCost>().Any(c =>
                (c.CostType is AdditionalCostType.Tap or AdditionalCostType.Sacrifice)
                && ReferenceEquals(c.Permanent, source))
            ? source
            : null;

    /// <summary>
    /// CR 601.2g / 605.3a — make sure the floating pool holds the ability's
    /// mana cost before its costs are paid. When the pool already covers the
    /// cost, or the ability has no single mana cost, or its other costs cannot
    /// be paid, nothing happens (the activation then succeeds or fails as
    /// before). Otherwise the player is asked for mana sources, exactly as for
    /// a spell; an empty answer means "auto-pay", and the chosen sources' mana
    /// abilities are activated into the pool.
    ///
    /// <para>Everything is read under the ability's spend context (CR 106.4):
    /// mana a source may spend only on creature spells (Ancient Ziggurat) does
    /// not count and is not tapped. An answer that cannot pay (too few
    /// sources, or the source the cost itself taps or sacrifices) is refused
    /// with a reason by a seat that validates its answers, keeping the prompt
    /// open; from any other seat nothing is tapped and the activation fails at
    /// payment.</para>
    ///
    /// <para>Returns null when the player cancelled; otherwise the mana made
    /// here, which the caller reverses if the activation then fails
    /// (CR 732.1).</para>
    /// </summary>
    public static async Task<ProducedMana?> EnsureInPoolAsync(
        Player actor,
        IActivatedAbility ability,
        IReadOnlyList<ICost> costs,
        IPlayerAgent agent,
        GameContext ctx,
        ManaPaymentResolver resolver,
        CancellationToken ct = default)
    {
        var source = ability.Source as ICard;
        var spend = ManaSpendContext.ForAbilityCost(source);
        var payment = new CostPayment();
        if (payment.CanPayCosts(actor, costs, spend)) return ProducedMana.None;
        if (ManaPart(costs, actor, source) is not { } mana) return ProducedMana.None;
        if (!payment.CanPayCosts(actor, NonMana(costs), spend)) return ProducedMana.None;

        var exclude = SourceSpentByCost(costs, source);
        if (source is null) return ProducedMana.None;
        var cost = TotalCost.OfMana(mana, spend, what: "this ability");
        var context = resolver.Context(actor, exclude);
        var request = new PaymentRequest(cost, context, source);
        // Nothing the player has can pay (no choice of pips is left to make):
        // no prompt with no answer; the activation fails at payment, unpaid.
        // A source the engine does not propose (one whose cost sacrifices,
        // #3683) still counts: the player names it at the prompt.
        if (!request.AutoPayAvailable && mana.PhyrexianPips.Count == 0 && !Payment.IsPayable(cost, context))
            return ProducedMana.None;
        if (await Payment.AskAsync(request, agent, ctx, ct).ConfigureAwait(false) is not { } plan) return null;
        // Every permanent untapped now: a mana ability's own cost can tap one
        // that is not a source (Springleaf Drum taps a creature).
        var before = actor.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => !p.IsTapped).ToList();
        var produced = Payment.Activate(cost, plan, context, out var all);
        return all ? produced! : ProducedMana.None;
    }

    /// <summary>
    /// Why <paramref name="answer"/> cannot pay <paramref name="mana"/> for
    /// <paramref name="what"/> (an ability, or a spell by name), or null when it
    /// can (CR 601.2g, 106.4). Casts and activations share this rule: the named
    /// sources, each through an ability whose mana the spend may use, must pay
    /// the cost together with the floating mana.
    /// </summary>
    internal static ManaPaymentProblem? RefusalFor(Player actor, ManaCost mana, SourceChoice answer, ICard? exclude,
        ManaSpendContext spend, ManaPaymentResolver resolver, bool autoAvailable, string what)
    {
        // #3885 — CR 601.2b: a person announces the Phyrexian pips paid with
        // life. An answer that names none pays every pip with mana; the engine
        // never spends life the player did not name.
        if (mana.PhyrexianPips.Count > 0 && answer.PhyrexianLife is null)
            answer = answer with { PhyrexianLife = Array.Empty<ManaColor>() };
        // CR 107.4f / 119.4 — Phyrexian pips the player pays with life must be
        // pips of this cost, and the player must be able to pay that life.
        if (answer.PhyrexianLife is { Count: > 0 } life)
        {
            if (mana.PhyrexianPips.Count == 0 || !mana.HasPhyrexianPips(life))
                return new(ManaPaymentProblemKind.LifeNotPayable, Array.Empty<ICard>(),
                    $"{mana.ToBraceString()} for {what} does not have those Phyrexian pips to pay with life (CR 107.4f).");
            if (!Majik.Core.Rules.LifePayment.CanPay(actor, 2 * life.Count))
                return new(ManaPaymentProblemKind.LifeNotPayable, Array.Empty<ICard>(),
                    $"You cannot pay {2 * life.Count} life with {actor.LifeTotal} life (CR 119.4).");
        }
        // Pips left to mana that the mana cannot pay: the player names them.
        var leftToMana = mana.PhyrexianPips.Count > (answer.PhyrexianLife?.Count ?? 0);
        if (answer.Sources.Count == 0)
        {
            if (answer.PhyrexianLife is null)
                return autoAvailable ? null
                    : resolver.OptionsFor(actor, mana, spend, exclude, autoAvailable: false).AutoPayUnavailable;
            var poolPays = (spend is { } sp ? actor.SpendablePool(sp) : actor.ManaPool.Counts).CanPay(mana.PayPhyrexian(answer.PhyrexianLife));
            if (poolPays || resolver.TryAutoSelectSources(actor, mana, answer, out _, exclude, spend)) return null;
            return leftToMana ? ManaPaymentResolver.PhyrexianChoiceNeeded(mana, answer.PhyrexianLife)
                : new(ManaPaymentProblemKind.TooFewSources, Array.Empty<ICard>(),
                    $"Your untapped sources cannot pay the rest of {mana.ToBraceString()} for {what} after the life; choose sources, or cancel (CR 601.2g).");
        }
        // CR 107.4f — with the life pips named, the named sources pay the rest.
        var problem = resolver.ProblemWith(actor, answer.PhyrexianLife is { } paid ? mana.PayPhyrexian(paid) : mana,
            answer.Sources, spend, exclude, what);
        return problem is { Kind: ManaPaymentProblemKind.SourcesDoNotPay } && leftToMana
            ? ManaPaymentResolver.PhyrexianChoiceNeeded(mana, answer.PhyrexianLife!)
            : problem;
    }

    /// <summary>
    /// CR 601.2g / 605.3a — whether <paramref name="actor"/> could pay
    /// <paramref name="mana"/> from the floating pool and their untapped mana
    /// sources, any of them: a source auto-pay does not use (its cost
    /// sacrifices, #3683) is named by the player at the prompt.
    /// </summary>
    public static bool CanProduce(Player actor, ManaCost mana, ManaPaymentResolver resolver)
        => new ManaCostCost(mana).CanPay(actor)
            || resolver.TrySelectSourcesAllowing(actor, mana, _ => true, out _, exclude: null, ManaSpendContext.None);

    /// <summary>
    /// CR 601.2h — pay <paramref name="cost"/>, a part of a cost paid with no
    /// prompt of its own (escalate's extra mana, a cost increase on a free
    /// cast): as the engine proposes (the floating mana, else selected
    /// sources); when it has no proposal (only a source that is sacrificed
    /// can pay, a Treasure, #3683), the player is asked as for any cost. Null
    /// when it is not paid.
    /// </summary>
    public static async Task<PaymentReceipt?> PayNowAsync(
        TotalCost cost, PaymentContext context, ICard? subject, IPlayerAgent agent, GameContext ctx,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(context);
        var plan = Payment.Propose(cost, context);
        if (plan is null)
        {
            var request = new PaymentRequest(cost, context, subject);
            plan = await Payment.AskAsync(request, agent, ctx, ct).ConfigureAwait(false);
            if (plan is null) return null;
        }
        var receipt = Payment.Execute(cost, plan, context);
        return receipt.Paid ? receipt : null;
    }

    /// <summary>
    /// CR 601.2g / 605.3a — make sure the floating pool holds
    /// <paramref name="mana"/>, a cost that is not an ability's (an attack tax,
    /// CR 508.1g): the player is asked how it is paid as for a spell, and the
    /// mana abilities of the plan are activated into the pool.
    /// <paramref name="subject"/> is the card the payment is for. Returns
    /// false when the player cancelled or the mana can't be produced.
    /// </summary>
    public static async Task<bool> EnsureInPoolAsync(
        Player actor,
        ManaCost mana,
        ICard subject,
        IPlayerAgent agent,
        GameContext ctx,
        ManaPaymentResolver resolver,
        CancellationToken ct = default)
    {
        if (new ManaCostCost(mana).CanPay(actor)) return true;
        // CR 106.4 — the same rule as a spell's or an ability's mana: this cost
        // is neither, so mana with a spend restriction does not pay it.
        var cost = TotalCost.OfMana(mana, ManaSpendContext.None, what: subject.Name);
        var context = resolver.Context(actor, exclude: null);
        // The engine's proposal is taken only when it has one: when only a
        // source it does not propose can pay (a Treasure, #3683), that answer
        // is refused with the reason instead of silently meaning "not paid".
        var request = new PaymentRequest(cost, context, subject);
        if (await Payment.AskAsync(request, agent, ctx, ct).ConfigureAwait(false) is not { } plan) return false;
        Payment.Activate(cost, plan, context, out _);
        return new ManaCostCost(mana).CanPay(actor);
    }
}

/// <summary>
/// The mana abilities a mana step activated (CR 601.2g, 602.2b, 605.3a), each
/// with what activating it did. When the action then turns out illegal,
/// <see cref="Reverse"/> takes them back, last first (CR 732.1): the permanents
/// the ability tapped are untapped, the mana it added leaves the pool and what
/// it caused to trigger is not put on the stack.
/// <para>Not reversed, as CR 732.1 allows or requires: an ability whose cost
/// did more than tap (a Treasure's sacrifice, life paid, damage taken, a
/// counter, mana: #3759); one that moved cards of a library; and one whose
/// mana was spent on an ability that stays. Their mana stays in the pool.</para>
/// </summary>
public sealed class ProducedMana
{
    private sealed record Activation(
        IManaAbility Ability, ManaCost Made, IReadOnlyList<ManaUnit> Added, IReadOnlyList<Permanent> Tapped,
        IReadOnlyList<ITriggeredAbility> Triggered, bool TouchedALibrary);

    /// <summary>Nothing was produced (the pool already paid, or nothing could).</summary>
    public static ProducedMana None => new(null);

    private readonly Player? _payer;
    private readonly List<Activation> _activations = new();
    private IReadOnlyList<string>? _kept;

    internal ProducedMana(Player? payer) => _payer = payer;

    public bool IsEmpty => _activations.Count == 0;

    /// <summary>Each ability activated and the mana it made.</summary>
    internal IReadOnlyList<(IManaAbility Ability, ManaCost Produced)> Produced =>
        _activations.Select(a => (a.Ability, a.Made)).ToList();

    /// <summary>Activate <paramref name="ability"/>, noting what it does. False
    /// when it is refused, with nothing done.</summary>
    internal bool Activate(IManaAbility ability, ManaPaymentResolver search)
    {
        var payer = _payer!;
        var triggers = payer.Game?.Services.Triggers;
        var queued = triggers?.PendingCount ?? 0;
        var pool = payer.ManaPool.Units.ToList();
        var untapped = payer.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => !p.IsTapped).ToList();
        var libraries = LibrarySizes(payer);
        if (search.TryProduce(ability, payer) is not { } made) return false;

        var added = payer.ManaPool.Units.Where(u => !pool.Remove(u)).ToList();
        _activations.Add(new Activation(ability, made, added, untapped.Where(p => p.IsTapped).ToList(),
            triggers?.QueuedSince(queued) ?? Array.Empty<ITriggeredAbility>(),
            !libraries.SequenceEqual(LibrarySizes(payer))));
        return true;
    }

    private static List<int> LibrarySizes(Player payer) =>
        (payer.Game?.Players ?? (IReadOnlyList<Player>)[payer]).Select(p => p.Zones.Library.GetCards().Count()).ToList();

    /// <summary>Take the activations back. Returns each one that stays, with why.</summary>
    public IReadOnlyList<string> Reverse()
    {
        if (_kept is not null) return _kept;
        var kept = new List<string>();
        for (var i = _activations.Count - 1; i >= 0; i--)
        {
            var activation = _activations[i];
            var name = (activation.Ability.Source as ICard)?.Name ?? "A mana ability";
            if (activation.TouchedALibrary)
                kept.Add($"{name}: it moved cards of a library, which may not be reversed (CR 732.1).");
            else if (!activation.Ability.CostOnlyTaps)
                kept.Add($"{name}: its cost did more than tap, so it stays activated (CR 732.1).");
            else if (!Holds(activation.Added))
                kept.Add($"{name}: its mana was spent on a mana ability that stays (CR 732.1).");
            else
            {
                _payer!.TakeBackMana(activation.Added);
                foreach (var permanent in activation.Tapped)
                {
                    if (permanent.Zone == Zones.ZoneType.Battlefield) permanent.ReverseTap(); // CR 732.1: reversed, not untapped
                }
                _payer.Game?.Services.Triggers.Withdraw(activation.Triggered);
            }
        }
        return _kept = kept;
    }

    private bool Holds(IReadOnlyList<ManaUnit> units)
    {
        var pool = _payer!.ManaPool.Units.ToList();
        return units.All(pool.Remove);
    }
}
