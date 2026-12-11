using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

public enum ObjectCostAction { Discard, Sacrifice }

public enum CostNames { Unrestricted, Same, Different }

/// <summary>Extra requirements on a complete payment (CR 118.3). When slots
/// are supplied, each slot needs a distinct object matching its own filter.</summary>
public sealed record ObjectCostGroup(
    ImmutableArray<ObjectFilter> Slots = default,
    CostNames Names = CostNames.Unrestricted,
    int? MinimumTotalPower = null);

/// <summary>The offer, choice and payment use the same eligible set and group
/// rules. A selected object is identified by its zone-change reference (CR 400.7).</summary>
internal sealed class ObjectCostSelection
{
    private readonly ObjectFilter _filter;
    private readonly Func<Permanent, bool>? _legacy;
    private readonly ObjectCostGroup _group;
    private readonly ICard? _source;
    private ImmutableArray<ObjectRef> _chosen;
    private bool _fallbackIfInvalid;

    public ObjectCostSelection(ObjectCostAction action, ObjectFilter filter, int count, ICard? source,
        ObjectCostGroup? group = null, Func<Permanent, bool>? legacy = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        Action = action;
        Count = count;
        _source = source;
        _filter = filter;
        _legacy = legacy;
        _group = group ?? new();
        if (!_group.Slots.IsDefaultOrEmpty && _group.Slots.Length != count)
            throw new ArgumentException("The number of slot filters must equal the payment count.", nameof(group));
        ValidateFilter(filter);
        if (!_group.Slots.IsDefault)
            foreach (var requirement in _group.Slots) ValidateFilter(requirement);
    }

    public ObjectCostAction Action { get; }
    public int Count { get; }

    internal bool HasGroupConditions => !_group.Slots.IsDefaultOrEmpty
        || _group.Names != CostNames.Unrestricted || _group.MinimumTotalPower is not null;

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
        new(_source as Permanent, payer, (_source as Permanent)?.ActiveEffects) { CostSource = _source };

    public IReadOnlyList<Card> Candidates(Player payer, Func<ICard, bool>? exclude = null)
    {
        var scope = Scope(payer);
        IEnumerable<ICard> cards = Action == ObjectCostAction.Sacrifice
            ? SacrificeTradePolicy.LeastValuableFirst(SacrificeChoice.Eligible(payer, _ => true, new(_source, IsCost: true)), _source)
            : payer.Zones.Hand.GetCards();
        return cards.OfType<Card>().Where(card => exclude?.Invoke(card) != true
            && (Action == ObjectCostAction.Sacrifice || card.Zone == ZoneType.Hand)
            && (_legacy is null || card is Permanent permanent && _legacy(permanent))
            && LiveDefinition.Matches(_filter, scope, card)).ToList();
    }

    public bool CanPay(Player payer, Func<ICard, bool>? exclude = null) =>
        payer is not null && CanComplete(payer, Candidates(payer, exclude), []);

    public void Choose(IEnumerable<ICard>? cards, bool fallbackIfInvalid = false)
    {
        _chosen = cards is null ? default : cards.Cast<Card>().Select(c => c.Ref).ToImmutableArray();
        _fallbackIfInvalid = fallbackIfInvalid;
    }

    public async Task<IReadOnlyList<ICard>> ChooseAsync(Player payer, IDecisions decisions, GameContext game,
        string description, Func<ICard, bool>? exclude, CancellationToken ct, object? promptSource = null)
    {
        Choose(null);
        var candidates = Candidates(payer, exclude);
        var chosen = new List<Card>();
        if (!CanComplete(payer, candidates, chosen))
            throw new InvalidPlayerActionException($"Cannot pay {description}: there is no eligible selection (CR 118.3).");

        if (!HasGroupConditions)
        {
            var picks = await Ask(payer, decisions, game, candidates, Count, description, ct, promptSource).ConfigureAwait(false);
            Choose(picks);
            return picks;
        }

        // For a constrained group every offer must permit the remaining slots
        // to be filled. (The slots, when present, are announced in order.)
        while (chosen.Count < Count)
        {
            int next = chosen.Count;
            var options = candidates.Where(card => CanComplete(payer, candidates, [.. chosen, card])).ToList();
            var pick = await Ask(payer, decisions, game, options, 1, description, ct, promptSource).ConfigureAwait(false);
            if (pick.Count != 1)
                throw new InvalidPlayerActionException($"Cannot pay {description}: choice {next + 1} is missing.");
            chosen.Add((Card)pick[0]);
        }
        Choose(chosen);
        return chosen;
    }

    private async Task<IReadOnlyList<ICard>> Ask(Player payer, IDecisions decisions, GameContext game,
        IReadOnlyList<Card> eligible, int count, string description, CancellationToken ct, object? promptSource)
    {
        if (Action == ObjectCostAction.Discard)
        {
            var noun = count == 1 ? "a card" : $"{count} cards";
            return await CardChoice.ChooseForCostAsync(decisions, game, payer, eligible, count,
                $"Choose {noun} to discard ({description})", BotIntent.DiscardCost, ct).ConfigureAwait(false);
        }
        var permanents = eligible.Cast<Permanent>().ToList();
        var kind = SacrificeCostPrompt.What(description, count, permanents);
        return await SacrificeChoice.ChooseForCostAsync(decisions, game, payer, permanents,
            count, $"Choose {kind} to sacrifice ({description})", promptSource ?? _source, ct).ConfigureAwait(false);
    }

    internal bool AllowsGroup(Player payer, IReadOnlyList<ICard> cards) =>
        !HasGroupConditions || cards.Count == Count && CanComplete(payer, cards.Cast<Card>().ToList(), []);

    private bool CanComplete(Player payer, IReadOnlyList<Card> candidates, IReadOnlyList<Card> prefix) =>
        Complete(payer, candidates, prefix) is not null;

    private IReadOnlyList<Card>? Complete(Player payer, IReadOnlyList<Card> candidates, IReadOnlyList<Card> prefix)
    {
        if (candidates.Count < Count || prefix.Count > Count || prefix.Distinct(ReferenceEqualityComparer.Instance).Count() != prefix.Count)
            return null;
        if (!HasGroupConditions)
            return prefix.Concat(candidates.Where(c => !prefix.Contains(c))).Take(Count).ToList();

        var scope = Scope(payer);
        var selected = prefix.ToList();
        if (!selected.Select((card, i) => FitsSlot(i, card, scope)).All(matches => matches)) return null;
        if (!Search(0)) return null;
        return selected;

        bool Search(int start)
        {
            if (!NamesMatch(selected)) return false;
            if (selected.Count == Count)
                return _group.MinimumTotalPower is not { } minimum
                    || selected.Sum(card => (long)PaidObjectView.PowerOf(card)) >= minimum;

            // Unordered groups need combinations, while separate slots need permutations.
            for (int i = start; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (selected.Contains(candidate) || !FitsSlot(selected.Count, candidate, scope)) continue;
                selected.Add(candidate);
                if (Search(_group.Slots.IsDefaultOrEmpty ? i + 1 : 0)) return true;
                selected.RemoveAt(selected.Count - 1);
            }
            return false;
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
        if (!_chosen.IsDefault && _chosen.Length == Count && _chosen.Distinct().Count() == Count)
        {
            var chosen = _chosen.Select(reference => candidates.FirstOrDefault(card => card.Ref == reference))
                .OfType<Card>().ToList();
            if (chosen.Count == Count) selected = Complete(payer, chosen, []);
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
