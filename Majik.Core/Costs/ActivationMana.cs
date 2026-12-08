using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Mana;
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
        var autoAvailable = resolver.TryAutoSelectSources(actor, mana, out _, exclude, spend);
        // Nothing the player has can pay (no choice of pips is left to make):
        // no prompt with no answer; the activation fails at payment, unpaid.
        // A source auto-pay does not use (one whose cost sacrifices, #3683)
        // still counts: the player names it at the prompt.
        if (!autoAvailable && mana.PhyrexianPips.Count == 0
            && !resolver.TrySelectSourcesAllowing(actor, mana, _ => true, out _, exclude, spend)) return ProducedMana.None;
        var subject = new ManaPaymentSubject(source, null, autoAvailable)
        {
            Spend = spend,
            Refusal = answer => RefusalFor(actor, mana, answer, exclude, spend, resolver, autoAvailable, "this ability"),
            Options = OptionsFor(actor, mana, exclude, spend, resolver, autoAvailable),
        };
        var chosen = await agent.ChooseManaSourcesForAsync(ctx, mana, subject, ct).ConfigureAwait(false);
        if (chosen.IsCancelled) return null;
        if (chosen.Sources.Count == 0
            && resolver.TryAutoSelectSources(actor, mana, chosen, out var auto, exclude, spend))
        {
            chosen = auto;
        }
        if (exclude is not null && chosen.Sources.Any(s => ReferenceEquals(s, exclude))) return ProducedMana.None;
        try { await ChooseSacrificesAsync(actor, mana, chosen, spend, resolver, agent, ctx, ct).ConfigureAwait(false); }
        catch (CastCancelledException) { return null; }
        // Every permanent untapped now: a mana ability's own cost can tap one
        // that is not a source (Springleaf Drum taps a creature).
        var before = actor.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => !p.IsTapped).ToList();
        return resolver.ProduceFor(actor, mana, chosen, spend, out var produced)
            ? new ProducedMana(actor, produced, before)
            : ProducedMana.None;
    }

    /// <summary>
    /// Why <paramref name="answer"/> cannot pay <paramref name="mana"/> for
    /// <paramref name="what"/> (an ability, or a spell by name), or null when it
    /// can (CR 601.2g, 106.4). Casts and activations share this rule: the named
    /// sources, each through an ability whose mana the spend may use, must pay
    /// the cost together with the floating mana.
    /// </summary>
    public static ManaPaymentProblem? RefusalFor(Player actor, ManaCost mana, ManaPayment answer, ICard? exclude,
        ManaSpendContext spend, ManaPaymentResolver resolver, bool autoAvailable, string what)
    {
        if (answer.IsCancelled) return null;
        // CR 107.4f / 601.2h — an answer that leaves the Phyrexian pips to the
        // payment (ManaPayment.PhyrexianLife is null; a seat that is a program
        // answers so) pays as the payment will: the first of its splits that
        // pays, fewest life first. A person announces the pips paid with life
        // (#3885, CR 601.2b): a person's answer always names them, none
        // included (RemoteAgent), so the engine never spends life a person did
        // not name. This rule used to read "left to the payment" as "none with
        // life", which refused a bot's payment of {G/P} with life (#4610).
        if (mana.PhyrexianPips.Count > 0 && answer.PhyrexianLife is null)
        {
            ManaPaymentProblem? first = null;
            foreach (var split in ManaPaymentResolver.PhyrexianLifeSplits(actor, mana, answer))
            {
                var withSplit = RefusalFor(
                    actor, mana, answer with { PhyrexianLife = split }, exclude, spend, resolver, autoAvailable, what);
                if (withSplit is null) return null;
                first ??= withSplit;
            }
            // No split at all: not even the one that pays no life (it always is one).
            return first ?? RefusalFor(
                actor, mana, answer with { PhyrexianLife = Array.Empty<ManaColor>() }, exclude, spend, resolver, autoAvailable, what);
        }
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
    /// CR 601.2h / 602.2b / 605.3a — the player named sources whose mana
    /// abilities sacrifice a permanent they choose (Phyrexian Tower, Phyrexian
    /// Altar, Gilded Goose): ask which, through the shared sacrifice choice,
    /// before any source is activated. Auto-pay never reaches here with such a
    /// source: it never chooses a sacrifice. Cancel throws
    /// <see cref="CastCancelledException"/> with nothing paid (CR 732.1).
    /// </summary>
    public static async Task ChooseSacrificesAsync(
        Player actor, ManaCost mana, ManaPayment payment, ManaSpendContext? spend,
        ManaPaymentResolver resolver, IPlayerAgent agent, GameContext ctx, CancellationToken ct = default)
    {
        if (payment.IsCancelled || payment.Sources.Count == 0) return;
        foreach (var sacrifice in resolver.SacrificeChoicesFor(actor, mana, payment, spend))
        {
            await SacrificeCostPrompt.ChooseAsync(sacrifice,
                (sacrifice as ICost)?.Description ?? "add mana", actor, null, agent, ctx, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether an empty answer (auto-pay) goes on to payment: auto-pay works,
    /// a Phyrexian pip leaves the mana-or-life choice to the payment, or no
    /// source can pay at all (the payment then fails and the cast is reversed,
    /// CR 732.1). Otherwise only sources auto-pay does not use can pay, and the
    /// empty answer is refused with the reason (#3916).
    /// </summary>
    public static bool EmptyAnswerGoesToPayment(Player actor, ManaCost mana, ManaSpendContext spend,
        ManaPaymentResolver resolver, bool autoAvailable) =>
        autoAvailable || mana.PhyrexianPips.Count > 0
        || !resolver.TrySelectSourcesAllowing(actor, mana, _ => true, out _, exclude: null, spend);

    /// <summary>#3916 — what the prompt for <paramref name="mana"/> offers: the
    /// sources the player may name and why auto-pay is unavailable.</summary>
    public static Func<ManaPaymentOptions> OptionsFor(Player actor, ManaCost mana, ICard? exclude,
        ManaSpendContext spend, ManaPaymentResolver resolver, bool autoAvailable) =>
        () => resolver.OptionsFor(actor, mana, spend, exclude, autoAvailable);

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
    /// CR 601.2h — pay <paramref name="mana"/>, a part of a cost paid with no
    /// prompt of its own (escalate's extra mana, a cost increase on a free
    /// cast): from the floating pool, else auto-pay; when only a source auto-pay
    /// does not use can pay (a Treasure, #3683), the player is asked for
    /// sources as for any mana cost. False when it is not paid.
    /// </summary>
    public static async Task<bool> PayNowAsync(
        Player actor, ManaCost mana, ICard subject, IPlayerAgent agent, GameContext ctx,
        ManaPaymentResolver resolver, Func<ManaPayment, bool> pay, CancellationToken ct = default)
    {
        if (mana.TotalValue == 0) return true;
        if (actor.ManaPool.CanPay(mana)) return pay(ManaPayment.Empty);
        if (resolver.TryAutoSelectSources(actor, mana, out var auto)) return pay(auto);
        if (!await EnsureInPoolAsync(actor, mana, subject, agent, ctx, resolver, ct).ConfigureAwait(false)) return false;
        return pay(ManaPayment.Empty);
    }

    /// <summary>
    /// CR 601.2g / 605.3a — make sure the floating pool holds
    /// <paramref name="mana"/>, a cost that is not an ability's (an attack tax,
    /// CR 508.1g): the player is asked for mana sources as for a spell, an empty
    /// answer means "auto-pay", and the chosen sources' mana abilities are
    /// activated into the pool. <paramref name="subject"/> is the card the
    /// payment is for. Returns false when the player cancelled or the mana
    /// can't be produced.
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
        var spend = ManaSpendContext.None;
        var autoOk = resolver.TryAutoSelectSources(actor, mana, out var auto, exclude: null, spend);
        var paymentSubject = new ManaPaymentSubject(subject, null, autoOk)
        {
            Spend = spend,
            // An empty answer is auto-pay only when auto-pay can pay: when only a
            // source auto-pay does not use can complete it (a Treasure, #3683),
            // "auto-pay" is refused with the reason instead of silently
            // meaning "not paid".
            Refusal = answer => RefusalFor(actor, mana, answer, exclude: null, spend, resolver, autoAvailable: autoOk, subject.Name),
            Options = OptionsFor(actor, mana, exclude: null, spend, resolver, autoOk),
        };
        var chosen = await agent.ChooseManaSourcesForAsync(ctx, mana, paymentSubject, ct).ConfigureAwait(false);
        if (chosen.IsCancelled) return false;
        if (chosen.Sources.Count == 0)
        {
            if (chosen.PhyrexianLife is not null)
            {
                if (!resolver.TryAutoSelectSources(actor, mana, chosen, out auto, exclude: null, spend)) return false;
            }
            else if (!autoOk) return false;
            chosen = auto;
        }
        try { await ChooseSacrificesAsync(actor, mana, chosen, spend, resolver, agent, ctx, ct).ConfigureAwait(false); }
        catch (CastCancelledException) { return false; }
        resolver.ProduceFor(actor, mana, chosen, spend);
        return new ManaCostCost(mana).CanPay(actor);
    }
}

/// <summary>
/// The mana abilities an activation's mana step activated (CR 605.3a). When
/// the activation then turns out illegal, <see cref="Reverse"/> undoes them
/// (CR 732.1): every permanent the step tapped (the sources, and a creature
/// Springleaf Drum's cost tapped) is untapped, and the units of mana the
/// sources added leave the pool. Not reversed: a source sacrificed for
/// its mana stays in the graveyard with its mana floating, and life paid for
/// mana is not given back (#3759).
/// </summary>
public sealed class ProducedMana
{
    /// <summary>Nothing was produced (the pool already paid, or nothing could).</summary>
    public static ProducedMana None { get; } = new(null, Array.Empty<(IManaAbility, ManaCost)>(), Array.Empty<Permanent>());

    private readonly Player? _payer;
    private readonly IReadOnlyList<(IManaAbility Ability, ManaCost Produced)> _produced;
    private readonly IReadOnlyList<Permanent> _untappedBefore;
    private bool _reversed;

    internal ProducedMana(Player? payer, IReadOnlyList<(IManaAbility Ability, ManaCost Produced)> produced,
        IReadOnlyList<Permanent> untappedBefore)
    {
        _payer = payer;
        _produced = produced;
        _untappedBefore = untappedBefore;
    }

    public bool IsEmpty => _produced.Count == 0;

    public void Reverse()
    {
        if (_reversed || _payer is null) return;
        _reversed = true;
        foreach (var (ability, m) in _produced)
        {
            // Only a source that is still there is reversed; a source
            // sacrificed for mana (Wild Cantor, a Treasure) cannot be, and its
            // mana stays. Life paid for mana (a pain land, Fiery Islet) is not
            // given back either (#3759).
            if (ability.Source is not Permanent perm || perm.Zone != Zones.ZoneType.Battlefield) continue;
            if (!_untappedBefore.Contains(perm)) continue;
            _payer.TakeBackMana(Majik.Core.Services.ManaAbilityActivator.UnitsOf(ability, m));
        }

        // Untap everything the mana step tapped: the sources, and a permanent a
        // mana ability's own cost tapped (the creature Springleaf Drum taps).
        foreach (var perm in _untappedBefore)
        {
            if (perm.Zone == Zones.ZoneType.Battlefield) perm.ReverseTap(); // CR 732.1: reversed, not untapped
        }
    }
}
