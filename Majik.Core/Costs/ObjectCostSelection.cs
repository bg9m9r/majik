using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

public enum ObjectCostAction { Discard, Sacrifice }

public enum CostNames { Unrestricted, Same, Different }

/// <summary>An optional maximum above the minimum in a variable payment.
/// Null permits any number of eligible objects.</summary>
public sealed record ObjectCostRange(int? Maximum = null);

/// <summary>Extra requirements on a complete payment (CR 118.3). When slots
/// are supplied, each slot needs a distinct object matching its own filter.</summary>
public sealed record ObjectCostGroup(
    ImmutableArray<ObjectFilter> Slots = default,
    CostNames Names = CostNames.Unrestricted,
    int? MinimumTotalPower = null,
    ObjectCostRange? Range = null);

/// <summary>The offer, choice and payment use the same eligible set and group
/// rules. A selected object is identified by its zone-change reference (CR 400.7).</summary>
internal sealed class ObjectCostSelection
{
    private readonly ObjectFilter _filter;
    private readonly Func<Permanent, bool>? _legacy;
    private readonly ObjectCostGroup _group;
    private readonly ICard? _source;
    private SacrificePayment? _payment;
    private ImmutableArray<ObjectRef> _chosen;
    private bool _fallbackIfInvalid;

    public ObjectCostSelection(ObjectCostAction action, ObjectFilter filter, int count, ICard? source,
        ObjectCostGroup? group = null, Func<Permanent, bool>? legacy = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, group?.Range is null ? 1 : 0);
        Action = action;
        Count = count;
        _source = source;
        _filter = filter;
        _legacy = legacy;
        _group = group ?? new();
        if (_group.Range?.Maximum is { } maximum) ArgumentOutOfRangeException.ThrowIfLessThan(maximum, count);
        if (!_group.Slots.IsDefaultOrEmpty && (_group.Slots.Length != count || _group.Range is not null))
            throw new ArgumentException("The number of slot filters must equal the payment count.", nameof(group));
        ValidateFilter(filter);
        if (!_group.Slots.IsDefault)
            foreach (var requirement in _group.Slots) ValidateFilter(requirement);
    }

    public ObjectCostAction Action { get; }
    public int Count { get; }
    internal int MaximumCount => _group.Range is null ? Count : _group.Range.Maximum ?? int.MaxValue;

    internal bool HasGroupConditions => !_group.Slots.IsDefaultOrEmpty
        || _group.Names != CostNames.Unrestricted || _group.MinimumTotalPower is not null || _group.Range is not null;
    internal bool NeedsGroupSearch => _group.Names != CostNames.Unrestricted
        || _group.MinimumTotalPower is not null;
    internal bool UsesOnlyCountAndPower => _group.Slots.IsDefaultOrEmpty && _group.Names == CostNames.Unrestricted;

    private static void ValidateFilter(ObjectFilter filter)
    {
        switch (filter)
        {
            case ObjectFilter.IsSuspected:
                throw ObjectFilter.IsSuspected.Unsupported();
            case ObjectFilter.And and:
                ValidateFilter(and.A);
                ValidateFilter(and.B);
                break;
            case ObjectFilter.Or or:
                ValidateFilter(or.A);
                ValidateFilter(or.B);
                break;
            case ObjectFilter.Not not:
                ValidateFilter(not.A);
                break;
            case ObjectFilter.YouControlOne control:
                ValidateFilter(control.Matching);
                break;
        }
    }

    private LiveScope Scope(Player payer) =>
        new(Source as Permanent, payer, (Source as Permanent)?.ActiveEffects) { CostSource = Source };

    private ICard? Source => _payment?.Cause.Source ?? _source;

    internal void Bind(Player payer, ICard? source)
    {
        source ??= Source;
        if (_payment is { } payment && ReferenceEquals(payment.Payer, payer) && ReferenceEquals(payment.Cause.Source, source))
            return;
        _payment = new(payer, new(source, IsCost: true));
    }

    internal SacrificePayment PaymentBy(Player payer) =>
        _payment is { } payment && ReferenceEquals(payment.Payer, payer)
            ? payment : new(payer, new(Source, IsCost: true));

    private IEnumerable<Card> Matching(Player payer, Func<ICard, bool>? exclude)
    {
        var scope = Scope(payer);
        var payment = PaymentBy(payer);
        IEnumerable<ICard> cards = Action == ObjectCostAction.Sacrifice
            ? SacrificeChoice.Controlled(payer).Where(card => SacrificeChoice.CanSacrifice(payment, card))
            : payer.Zones.Hand.GetCards();
        return cards.OfType<Card>().Where(card => exclude?.Invoke(card) != true
            && (Action == ObjectCostAction.Sacrifice || card.Zone == ZoneType.Hand)
            && (_legacy is null || card is Permanent permanent && _legacy(permanent))
            && LiveDefinition.Matches(_filter, scope, card));
    }

    public IReadOnlyList<Card> Candidates(Player payer, Func<ICard, bool>? exclude = null)
    {
        var matches = Matching(payer, exclude);
        return Action == ObjectCostAction.Sacrifice
            ? SacrificeTradePolicy.LeastValuableFirst(matches.Cast<Permanent>(), Source)
            : matches.ToList();
    }

    public bool CanPay(Player payer, Func<ICard, bool>? exclude = null) =>
        payer is not null && (HasGroupConditions
            ? CanComplete(payer, Matching(payer, exclude).ToList(), [])
            : Matching(payer, exclude).Take(Count).Count() == Count);

    public void Choose(IEnumerable<ICard>? cards, bool fallbackIfInvalid = false)
    {
        _chosen = cards is null ? default : cards.Cast<Card>().Select(c => c.Ref).ToImmutableArray();
        _fallbackIfInvalid = fallbackIfInvalid;
    }

    public async Task<IReadOnlyList<ICard>> ChooseFilteredObjectsAsync(Player payer, IDecisions decisions, GameContext game,
        string description, IReadOnlyList<Card> candidates, CancellationToken ct, object? promptSource = null)
    {
        Choose(null);
        var chosen = new List<Card>();
        if (!CanComplete(payer, candidates, chosen))
            throw new InvalidPlayerActionException($"Cannot pay {description}: there is no eligible selection (CR 118.3).");

        if (!HasGroupConditions)
        {
            var picks = await AskForFilteredObjectsAsync(payer, decisions, game, candidates, Count, description, ct, promptSource)
                .ConfigureAwait(false);
            Choose(picks);
            return picks;
        }

        // For a constrained group every offer must permit the remaining slots
        // to be filled. (The slots, when present, are announced in order.)
        while (chosen.Count < MaximumCount)
        {
            var options = candidates.Where(card => CanComplete(payer, candidates, [.. chosen, card])).ToList();
            var canFinish = AllowsGroup(payer, chosen);
            if (canFinish && options.Count == 0) break;
            var pick = await AskForFilteredObjectsAsync(payer, decisions, game, options, 1, description, ct, promptSource, canFinish)
                .ConfigureAwait(false);
            if (canFinish && pick.Count == 0) break;
            if (pick.Count != 1)
                throw new InvalidPlayerActionException($"Cannot finish paying {description}.");
            chosen.Add((Card)pick[0]);
        }
        Choose(chosen);
        return chosen;
    }

    internal async Task<IReadOnlyList<ICard>> AskForFilteredObjectsAsync(Player payer, IDecisions decisions, GameContext game,
        IReadOnlyList<Card> eligible, int count, string description, CancellationToken ct, object? promptSource,
        bool mayFinish = false)
    {
        if (Action == ObjectCostAction.Discard)
        {
            var noun = count == 1 ? "a card" : $"{count} cards";
            return await CardChoice.ChooseForCostAsync(decisions, game, payer, eligible, count,
                $"Choose {noun} to discard ({description})", BotIntent.DiscardCost, ct, mayFinish).ConfigureAwait(false);
        }
        var permanents = eligible.Cast<Permanent>().ToList();
        var kind = SacrificeCostPrompt.What(description, count, permanents);
        return await SacrificeChoice.ChooseForCostAsync(decisions, game, payer, permanents,
            count, $"Choose {kind} to sacrifice ({description})", promptSource ?? Source, ct, mayFinish).ConfigureAwait(false);
    }

    internal bool AllowsGroup(Player payer, IReadOnlyList<ICard> cards) =>
        cards.Count >= Count && cards.Count <= MaximumCount && cards.Distinct().Count() == cards.Count
        && (!HasGroupConditions || CanComplete(payer, cards.Cast<Card>().ToArray(), cards.Cast<Card>().ToArray()));

    private bool CanComplete(Player payer, IReadOnlyList<Card> candidates, IReadOnlyList<Card> prefix) =>
        Complete(payer, candidates, prefix) is not null;

    internal IReadOnlyList<IReadOnlyList<ICard>>? Slots(Player payer, IReadOnlyList<ICard> candidates,
        IReadOnlyList<ICard> prefix)
    {
        if (prefix.Count > MaximumCount) return null;
        if (_group.Slots.IsDefaultOrEmpty)
            return Enumerable.Repeat(candidates, Math.Max(0, Count - prefix.Count)).ToArray();
        var scope = Scope(payer);
        if (prefix.Select((card, i) => FitsSlot(i, (Card)card, scope)).Any(fits => !fits)) return null;
        return Enumerable.Range(prefix.Count, Count - prefix.Count)
            .Select(i => (IReadOnlyList<ICard>)candidates.Where(card => FitsSlot(i, (Card)card, scope)).ToArray())
            .ToArray();
    }

    internal IReadOnlyList<Card>? Complete(Player payer, IReadOnlyList<Card> candidates, IReadOnlyList<Card> prefix,
        Func<Card, bool>? tryReserve = null)
    {
        if (candidates.Count < Count || prefix.Count > MaximumCount || prefix.Distinct().Count() != prefix.Count)
            return null;
        if (!HasGroupConditions)
            return [.. prefix, .. candidates.Where(card => !prefix.Contains(card)).Take(Count - prefix.Count)];
        if (!NeedsGroupSearch)
            return Slots(payer, candidates, prefix) is { } slots
                && ObjectPayment.Match(slots, prefix.Contains) is { } matched
                ? [.. prefix, .. matched.Cast<Card>()] : null;
        if (!UsesOnlyCountAndPower || _group.MinimumTotalPower is not { } threshold)
            return Groups(payer, candidates, prefix).FirstOrDefault();

        var remaining = candidates.Where(card => !prefix.Contains(card));
        var picks = prefix.ToList();
        long power = prefix.Sum(card => (long)PaidObjectView.PowerOf(card));
        foreach (var candidate in remaining.Select(card => (Card: card, Power: PaidObjectView.PowerOf(card)))
                     .OrderByDescending(candidate => candidate.Power))
        {
            if (picks.Count >= Count && power >= threshold) return picks;
            if (picks.Count == MaximumCount || (picks.Count >= Count && candidate.Power <= 0)) return null;
            if (tryReserve?.Invoke(candidate.Card) == false) continue;
            picks.Add(candidate.Card);
            power += candidate.Power;
        }
        return picks.Count >= Count && power >= threshold ? picks : null;
    }

    internal IEnumerable<IReadOnlyList<Card>> Groups(
        Player payer, IReadOnlyList<Card> candidates, IReadOnlyList<Card> prefix)
    {
        if (candidates.Count < Count || prefix.Count > MaximumCount || prefix.Distinct().Count() != prefix.Count)
            yield break;
        if (_group.Slots.IsDefaultOrEmpty && _group.Names == CostNames.Unrestricted
            && _group.MinimumTotalPower is not null && Complete(payer, candidates, prefix) is null)
            yield break;

        var scope = Scope(payer);
        var selected = prefix.ToList();
        if (!selected.Select((card, i) => FitsSlot(i, card, scope)).All(matches => matches)) yield break;
        foreach (var group in Search(0)) yield return group;

        IEnumerable<IReadOnlyList<Card>> Search(int start)
        {
            if (!NamesMatch(selected)) yield break;
            if (selected.Count >= Count && (_group.MinimumTotalPower is not { } minimum
                    || selected.Sum(card => (long)PaidObjectView.PowerOf(card)) >= minimum))
                yield return selected.ToArray();
            if (selected.Count == MaximumCount) yield break;

            // Unordered groups need combinations, while separate slots need permutations.
            for (int i = start; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (selected.Contains(candidate) || !FitsSlot(selected.Count, candidate, scope)) continue;
                selected.Add(candidate);
                foreach (var group in Search(_group.Slots.IsDefaultOrEmpty ? i + 1 : 0)) yield return group;
                selected.RemoveAt(selected.Count - 1);
            }
        }
    }

    private bool FitsSlot(int slot, Card card, LiveScope scope) =>
        _group.Slots.IsDefaultOrEmpty || LiveDefinition.Matches(_group.Slots[slot], scope, card);

    private bool NamesMatch(List<Card> cards)
    {
        if (_group.Names == CostNames.Unrestricted || cards.Count == 0) return true;
        // CR 201.2a-c: a card can have more than one name.
        var names = cards.Select(card => CardNames.Of(card).Select(CardData.CardNameAliases.Resolve)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)).ToList();
        if (names.Any(set => set.Count == 0)) return false;
        if (_group.Names == CostNames.Different)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return names.All(set => set.All(seen.Add));
        }
        return names[0].Any(name => names.All(set => set.Contains(name)));
    }

    public (IReadOnlyList<Card> Cards, ImmutableArray<PaidObject> Paid) Take(Player payer, string description,
        bool allowDefault)
    {
        ArgumentNullException.ThrowIfNull(payer);
        var candidates = Candidates(payer);
        // Each nominated reference must still identify one distinct eligible object (CR 118.10, 400.7).
        IReadOnlyList<Card>? selected = null;
        if (!_chosen.IsDefault && _chosen.Distinct().Count() == _chosen.Length)
        {
            var chosen = _chosen.Select(reference => candidates.FirstOrDefault(card => card.Ref == reference))
                .OfType<Card>().ToList();
            if (chosen.Count == _chosen.Length && AllowsGroup(payer, chosen)) selected = chosen;
        }
        if (selected is null && (_chosen.IsDefault || _fallbackIfInvalid) && (allowDefault || candidates.Count == Count))
            selected = Complete(payer, candidates, []);
        Choose(null);
        if (selected is null)
            throw new InvalidPlayerActionException($"Cannot pay {description}: the required objects were not chosen or are no longer eligible (CR 601.2h).");

        // CR 118.11, 608.2h - record the objects before any moves.
        return (selected, selected.Select(c => new PaidObject(c.Ref, PaidObjectView.Of(c))).ToImmutableArray());
    }
}
