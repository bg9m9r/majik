using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;

namespace Majik.Core.Payments;

/// <summary>CR 118.3, 601.2g–h: assign each consumed object to exactly one part
/// of the total. Mana activations remove their choices before this assignment.</summary>
internal static class ObjectPayment
{
    internal sealed record Entry(int Index, object Cost, ICard? Source, int? ExactCount = null, Part? Part = null)
    {
        public Entry Read(Player payer)
        {
            Bind(payer);
            var part = Describe(Cost, payer);
            if (part is not null && ExactCount is { } count) part = part with { Count = count, ExactCount = count };
            if (part?.Selection is { HasSlotFilters: true } selection)
                part = part with { SlotCandidates = selection.Slots(payer, part.Eligible, []) };
            return this with { Part = part };
        }

        public void Bind(Player payer)
        {
            CostWithSource.Bind(Cost, Source);
            if (Cost is IObjectSelectionCost selected) selected.Selection.Bind(payer, Source);
        }
    }

    internal sealed record Nomination(IReadOnlyList<ICard> Objects, bool Complete = false)
    {
        private readonly ObjectRef[] _references = Objects.Select(card => ((Card)card).Ref).ToArray();
        internal bool IsCurrent => Objects.Select((card, index) => ((Card)card).Ref == _references[index]).All(current => current);
    }

    internal sealed record Part(object Cost, IReadOnlyList<ICard> Eligible, int Count, string Text,
        BotIntent Intent, ObjectCostSelection? Selection = null)
    {
        // The tap chooser has its own printed action; its power constraint is
        // the same whole-group rule used for sacrificing creatures.
        internal ObjectCostSelection? GroupSelection { get; } =
            Cost is ITapChoiceCost { Requirement.TotalPower: { } power }
                ? new ObjectCostSelection(ObjectCostAction.Sacrifice, Targeting.ObjectFilter.Any, 0, null,
                    new ObjectCostGroup(MinimumTotalPower: power, Range: new()))
                : Selection;

        internal IReadOnlyList<IReadOnlyList<ICard>>? SlotCandidates { get; init; }

        internal int? ExactCount { get; init; }

        public int Maximum => ExactCount ?? (Cost is ITapChoiceCost { Requirement.TotalPower: not null } ? Eligible.Count : Selection?.MaximumCount ?? Count);

        public bool Allows(Player payer, IReadOnlyList<ICard> chosen) =>
            (ExactCount is null || chosen.Count == ExactCount) && (Cost is ITapChoiceCost tap ? tap.Requirement.Refusal(chosen.Cast<Permanent>().ToArray()) is null
                : Selection?.AllowsGroup(payer, chosen) ?? chosen.Count == Count);

        public Task<IReadOnlyList<ICard>> AskAsync(Player payer, IDecisions decisions, GameContext game,
            IReadOnlyList<ICard> candidates, object? source, bool mayFinish, CancellationToken ct, int count = 1) =>
            Selection is { } selection
                ? selection.AskForFilteredObjectsAsync(payer, decisions, game, candidates.Cast<Card>().ToArray(),
                    count, Text, ct, source, mayFinish)
                : AskLegacyAsync(payer, decisions, game, candidates, source, count, mayFinish, ct);

        private async Task<IReadOnlyList<ICard>> AskLegacyAsync(Player payer, IDecisions decisions, GameContext game,
            IReadOnlyList<ICard> candidates, object? source, int count, bool mayFinish, CancellationToken ct)
        {
            if (Intent != BotIntent.Sacrifice)
            {
                var noun = count == 1 ? "a card" : $"{count} cards";
                var prompt = Intent == BotIntent.DiscardCost
                    ? $"Choose {noun} to discard ({Text})"
                    : Cost is ITapChoiceCost ? $"Choose what to tap ({Text})"
                    : $"Choose {count} card{(count == 1 ? "" : "s")} ({Text})";
                return await CardChoice.ChooseForCostAsync(decisions, game, payer, candidates, count, prompt, Intent, ct, mayFinish)
                    .ConfigureAwait(false);
            }
            var permanents = candidates.Cast<Permanent>().ToArray();
            return await SacrificeChoice.ChooseForCostAsync(decisions, game, payer, permanents, count,
                $"Choose {SacrificeCostPrompt.What(Text, count, permanents)} to sacrifice ({Text})", source, ct, mayFinish)
                .ConfigureAwait(false);
        }

        public void Choose(IReadOnlyList<ICard>? cards) => ObjectPayment.Choose(Cost, cards);
    }

    internal static void Choose(object cost, IReadOnlyList<ICard>? cards)
    {
        switch (cost)
        {
            case IChooseAdditionalCostPayment chooser:
                chooser.ApplyChoice(cards ?? []);
                break;
            case ITapChoiceCost tap:
                tap.ChooseTapped(cards?.Cast<Permanent>().ToList());
                break;
            case ISacrificeChoiceCost { SacrificeCount: > 0 } sacrifice:
                sacrifice.ChoosePermanents(cards?.Cast<Permanent>().ToList() ?? []);
                break;
            case IObjectSelectionCost selected:
                selected.Selection.Choose(cards);
                break;
            case IChooseCardToDiscardCost discard:
                discard.Target = cards?.Single();
                break;
            case IChooseCardsCost many:
                many.ChooseCards(cards);
                break;
        }
    }

    public static bool ConsumesObjects(object cost) => cost switch
    {
        IChooseCostOption { ChosenOption: null } => false,
        RevealCardOrPayManaAdditionalCost or RemoveLoyaltyCounterCost => false,
        DiscardACardOrPayLifeAdditionalCost { ChosenOption: 1 } => false,
        DiscardACardOrPayManaAdditionalCost { ChosenOption: 1 } => false,
        ITapChoiceCost or IObjectSelectionCost or ISacrificeChoiceCost { SacrificeCount: > 0 }
            or IChooseCardToDiscardCost or IChooseCardsCost { CardCount: > 0 } => true,
        _ => false,
    };

    public static Part? Describe(object? cost, Player payer) => cost switch
    {
        ITapChoiceCost tap => new(cost, tap.EligibleToTap(payer), tap.Requirement.Count, tap.Description, BotIntent.None),
        IObjectSelectionCost selected => new(cost, selected.Selection.Candidates(payer),
            selected.Selection.Count, Description(cost),
            selected.Selection.Action == ObjectCostAction.Sacrifice ? BotIntent.Sacrifice : BotIntent.DiscardCost,
            selected.Selection),
        ISacrificeChoiceCost { SacrificeCount: > 0 } sacrifice => new(cost,
            sacrifice.EligiblePermanents(payer), sacrifice.SacrificeCount, Description(cost), BotIntent.Sacrifice),
        IChooseCardsCost { CardCount: > 0 } many => new(cost, many.EligibleCards(payer), many.CardCount,
            many.Description, many.ChoiceIntent),
        IChooseCardToDiscardCost discard => new(cost, discard.EligibleDiscards(payer), 1,
            discard.Description, BotIntent.DiscardCost),
        _ => null,
    };

    private static string Description(object cost) =>
        (cost as ICost)?.Description ?? (cost as IAdditionalCost)?.Description ?? "pay the cost";

    // CR 118.3: after one matching of the other slots, every candidate
    // reachable from a free object by alternating edges can be left free.
    internal static IReadOnlyList<ICard> Options(Player payer, IReadOnlyList<Entry> entries, Entry current,
        IReadOnlyList<ICard> prefix, IReadOnlyList<ICard> eligible, Func<ICard, bool> unavailable,
        Func<ICard, bool> unavailableToTap, Dictionary<int, Nomination> nominations)
    {
        var taps = current.Cost is ITapChoiceCost;
        var blocked = new HashSet<ICard>(prefix);
        var remaining = new List<IReadOnlyList<ICard>>();
        IReadOnlyList<ICard> next = eligible;
        foreach (var entry in entries.Where(e => (e.Cost is ITapChoiceCost) == taps))
        {
            var part = entry.Part!;
            if (nominations.TryGetValue(entry.Index, out var nominated))
            {
                blocked.UnionWith(nominated.Objects);
                continue;
            }
            var picks = entry.Index == current.Index ? prefix : [];
            var candidates = part.Eligible.Where(c => !(taps ? unavailableToTap(c) : unavailable(c))).ToArray();
            if (!TrySlots(payer, part, candidates, picks, out var slots))
            {
                return new GroupPaymentSearch(payer, entries.Where(e => (e.Cost is ITapChoiceCost) == taps),
                    nominations, taps ? unavailableToTap : unavailable).Options(current.Index, prefix);
            }
            if (entry.Index == current.Index && slots.Count > 0)
            {
                next = slots[0];
                remaining.AddRange(slots.Skip(1));
            }
            else remaining.AddRange(slots);
        }
        var assigned = Match(remaining, blocked.Contains);
        if (assigned is null) return [];
        var occupied = assigned.ToHashSet();
        var free = new HashSet<ICard>();
        bool MayFree(ICard card) => !blocked.Contains(card) && (!occupied.Contains(card) || free.Contains(card));
        bool changed;
        do
        {
            changed = false;
            for (var i = 0; i < remaining.Count; i++)
                if (!free.Contains(assigned[i]) && remaining[i].Any(MayFree))
                    changed |= free.Add(assigned[i]);
        } while (changed);
        return next.Where(MayFree).ToArray();

    }

    // Equal-power candidates turn a threshold into an ordinary minimum count.
    // This matters for overlapping groups of otherwise interchangeable tokens.
    private static bool TrySlots(Player payer, Part part, IReadOnlyList<ICard> eligible,
        IReadOnlyList<ICard> prefix, out IReadOnlyList<IReadOnlyList<ICard>> slots)
    {
        slots = [];
        var power = part.Cost is ITapChoiceCost tap ? tap.Requirement.TotalPower : part.Selection?.MinimumPower;
        if (power.HasValue && (part.Selection is null || part.Selection.UsesOnlyCountAndPower))
        {
            var remaining = power.Value - prefix.Sum(card => (long)PaidObjectView.PowerOf((Card)card));
            var count = Math.Max(0, part.Count - prefix.Count);
            if (eligible.Count == 0) return false;
            var strength = PaidObjectView.PowerOf((Card)eligible[0]);
            if (strength <= 0 || eligible.Any(card => PaidObjectView.PowerOf((Card)card) != strength)) return false;
            var needed = Math.Max(count, (remaining + strength - 1) / strength);
            if (needed > Math.Min(eligible.Count, part.Maximum) - prefix.Count)
                slots = [Array.Empty<ICard>()];
            else slots = Enumerable.Repeat(eligible, (int)needed).ToArray();
            return true;
        }
        if (part.Selection is { NeedsGroupSearch: true }) return false;
        if (part.SlotCandidates is { } filters)
        {
            if (prefix.Count > filters.Count || prefix.Where((c, i) => !filters[i].Contains(c)).Any())
                slots = [Array.Empty<ICard>()];
            else
            {
                var allowed = eligible.ToHashSet();
                slots = filters.Skip(prefix.Count).Select(slot => (IReadOnlyList<ICard>)slot.Where(allowed.Contains).ToArray()).ToArray();
            }
        }
        else slots = Enumerable.Repeat(eligible, Math.Max(0, part.Count - prefix.Count)).ToArray();
        return true;
    }

    public static bool CanFinish(Player payer, IReadOnlyList<Entry> costs, Func<ICard, bool> unavailable,
        Func<ICard, bool> unavailableToTap, IReadOnlyDictionary<int, Nomination>? nominations)
    {
        if (costs.Count == 1 && costs[0].ExactCount is null && costs[0].Cost is IObjectSelectionCost selected && nominations is not { Count: > 0 })
        {
            costs[0].Bind(payer);
            return selected.Selection.CanPay(payer, unavailable);
        }

        // CR 601.2h: tapping and moving are different resources. A tapped
        // mana source can still be sacrificed, but cannot pay another tap.
        foreach (var taps in costs.GroupBy(entry => entry.Cost is ITapChoiceCost))
            if (!Assign(payer, taps, taps.Key ? unavailableToTap : unavailable, nominations)) return false;
        return true;
    }

    private static bool Assign(Player payer, IEnumerable<Entry> costs, Func<ICard, bool> unavailable,
        IReadOnlyDictionary<int, Nomination>? nominations)
    {
        var used = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        var slots = new List<IReadOnlyList<ICard>>();
        var constrained = new List<(Part Part, IReadOnlyList<ICard> Prefix)>();
        foreach (var cost in costs)
        {
            if ((cost.Part ?? cost.Read(payer).Part) is not { } part) continue;
            var nomination = nominations?.GetValueOrDefault(cost.Index);
            var prefix = nomination?.Objects ?? [];
            if (nomination?.IsCurrent == false || prefix.Count > part.Maximum || prefix.Any(card =>
                    unavailable(card) || !part.Eligible.Contains(card) || !used.Add(card))) return false;
            if (nomination?.Complete == true)
            {
                if (!part.Allows(payer, prefix)) return false;
                continue;
            }
            var eligible = part.Eligible.Where(card => !unavailable(card)).ToArray();
            if (TrySlots(payer, part, eligible, prefix, out var ordinary)) slots.AddRange(ordinary);
            else constrained.Add((part, prefix));
        }
        if (constrained.Count > 1 || constrained.Any(group => !group.Part.GroupSelection!.UsesOnlyCountAndPower))
            return new GroupPaymentSearch(payer, costs, nominations, unavailable).CanFinish();
        var matching = Match(slots, used.Contains);
        if (matching is null) return false;
        if (constrained.Count == 0) return true;
        var (weighted, chosen) = constrained[0];
        var candidates = weighted.Eligible.Where(card => !unavailable(card) && (!used.Contains(card) || chosen.Contains(card)))
            .Cast<Card>().ToArray();
        // Sets that leave a matching for the ordinary slots form a matroid.
        // Taking the highest power card that preserves a matching maximizes
        // total power at each count, even when the slots share candidates.
        var occupied = matching.Select((card, slot) => (card, slot)).ToDictionary(x => x.card, x => x.slot);
        var reserved = new HashSet<ICard>(used);
        return weighted.GroupSelection!.Complete(payer, candidates, chosen.Cast<Card>().ToArray(),
            slots.Count == 0 ? null : TryReserve) is not null;

        bool TryReserve(Card card)
        {
            reserved.Add(card);
            if (!occupied.TryGetValue(card, out var slot)) return true;
            if (Relocate(slot, []))
            {
                occupied.Remove(card);
                return true;
            }
            reserved.Remove(card);
            return false;
        }

        bool Relocate(int slot, HashSet<ICard> seen)
        {
            foreach (var candidate in slots[slot])
            {
                if (reserved.Contains(candidate) || !seen.Add(candidate)) continue;
                if (occupied.TryGetValue(candidate, out var other) && !Relocate(other, seen)) continue;
                occupied[candidate] = slot;
                return true;
            }
            return false;
        }
    }

    public static IReadOnlyList<ICard>? Match(IReadOnlyList<IReadOnlyList<ICard>> slots, Func<ICard, bool> unavailable)
    {
        var assigned = new Dictionary<ICard, int>(ReferenceEqualityComparer.Instance);
        var objects = new ICard[slots.Count];
        for (var slot = 0; slot < slots.Count; slot++)
        {
            var free = slots[slot].FirstOrDefault(card => !unavailable(card) && !assigned.ContainsKey(card));
            if (free is null)
            {
                if (!Assign(slot, new(ReferenceEqualityComparer.Instance))) return null;
                continue;
            }
            assigned.Add(free, slot);
            objects[slot] = free;
        }
        return objects;

        bool Assign(int slot, HashSet<ICard> seen)
        {
            foreach (var card in slots[slot])
            {
                if (unavailable(card) || !seen.Add(card)) continue;
                if (assigned.TryGetValue(card, out var previous) && !Assign(previous, seen)) continue;
                assigned[card] = slot;
                objects[slot] = card;
                return true;
            }
            return false;
        }
    }
}
