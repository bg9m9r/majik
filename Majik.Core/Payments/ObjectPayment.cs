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
    internal sealed record Nomination(IReadOnlyList<ICard> Objects, bool Complete = false);

    internal sealed record Part(object Cost, IReadOnlyList<ICard> Eligible, int Count, string Text,
        BotIntent Intent, ObjectCostSelection? Selection = null)
    {
        public int Maximum => Selection?.MaximumCount ?? Count;

        public bool Allows(Player payer, IReadOnlyList<ICard> chosen) =>
            Selection?.AllowsGroup(payer, chosen) ?? chosen.Count == Count;

        public Task<IReadOnlyList<ICard>> AskAsync(Player payer, IDecisions decisions, GameContext game,
            IReadOnlyList<ICard> candidates, object? source, bool mayFinish, CancellationToken ct, int count = 1) =>
            Selection is { } selection
                ? selection.AskForFilteredObjectsAsync(payer, decisions, game, candidates.Cast<Card>().ToArray(),
                    count, Text, ct, source, mayFinish)
                : AskLegacyAsync(payer, decisions, game, candidates, source, count, ct);

        private async Task<IReadOnlyList<ICard>> AskLegacyAsync(Player payer, IDecisions decisions, GameContext game,
            IReadOnlyList<ICard> candidates, object? source, int count, CancellationToken ct)
        {
            if (Intent != BotIntent.Sacrifice)
            {
                var noun = count == 1 ? "a card" : $"{count} cards";
                var prompt = Intent == BotIntent.DiscardCost
                    ? $"Choose {noun} to discard ({Text})"
                    : $"Choose {count} card{(count == 1 ? "" : "s")} ({Text})";
                return await CardChoice.ChooseForCostAsync(decisions, game, payer, candidates, count, prompt, Intent, ct)
                    .ConfigureAwait(false);
            }
            var permanents = candidates.Cast<Permanent>().ToArray();
            return await SacrificeChoice.ChooseForCostAsync(decisions, game, payer, permanents, count,
                $"Choose {SacrificeCostPrompt.What(Text, count, permanents)} to sacrifice ({Text})", source, ct)
                .ConfigureAwait(false);
        }

        public void Choose(IReadOnlyList<ICard>? cards)
        {
            switch (Cost)
            {
                case ISacrificeChoiceCost sacrifice when Intent == BotIntent.Sacrifice:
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
    }

    public static bool ConsumesObjects(object cost) => cost switch
    {
        IChooseCostOption { ChosenOption: null } => false,
        RevealCardOrPayManaAdditionalCost or RemoveLoyaltyCounterCost => false,
        DiscardACardOrPayLifeAdditionalCost { ChosenOption: 1 } => false,
        DiscardACardOrPayManaAdditionalCost { ChosenOption: 1 } => false,
        IObjectSelectionCost or ISacrificeChoiceCost { SacrificeCount: > 0 }
            or IChooseCardToDiscardCost or IChooseCardsCost { CardCount: > 0 } => true,
        _ => false,
    };

    public static Part? Describe(object? cost, Player payer) => cost switch
    {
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

    public static bool CanFinish(Player payer, IReadOnlyList<object> costs, Func<ICard, bool> unavailable,
        IReadOnlyDictionary<object, Nomination>? nominations)
    {
        if (costs.Count == 1 && costs[0] is IObjectSelectionCost selected && nominations is not { Count: > 0 })
            return selected.Selection.CanPay(payer, unavailable);

        var used = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        var slots = new List<IReadOnlyList<ICard>>();
        var constrained = new List<(Part Part, IReadOnlyList<ICard> Prefix)>();
        foreach (var cost in costs)
        {
            if (Describe(cost, payer) is not { } part) continue;
            var nomination = nominations?.GetValueOrDefault(cost);
            var prefix = nomination?.Objects ?? [];
            if (prefix.Count > part.Maximum || prefix.Any(card =>
                    unavailable(card) || !part.Eligible.Contains(card) || !used.Add(card))) return false;
            if (nomination?.Complete == true)
            {
                if (!part.Allows(payer, prefix)) return false;
                continue;
            }
            if (part.Selection is { NeedsGroupSearch: true })
                constrained.Add((part, prefix));
            else
            {
                var eligible = part.Eligible.Where(card => !unavailable(card)).ToArray();
                if (part.Selection is { } selection)
                {
                    if (selection.Slots(payer, eligible, prefix) is not { } remaining) return false;
                    slots.AddRange(remaining);
                }
                else
                    for (var i = prefix.Count; i < part.Count; i++) slots.Add(eligible);
            }
        }
        return AssignGroups(0);

        bool AssignGroups(int index)
        {
            if (Match(slots, used.Contains) is null) return false;
            if (index == constrained.Count) return true;
            var (part, prefix) = constrained[index];
            var eligible = part.Eligible.Where(card => !unavailable(card) && (!used.Contains(card) || prefix.Contains(card)))
                .Cast<Card>().ToArray();
            var selection = part.Selection!;
            if (index == constrained.Count - 1 && (slots.Count == 0 || selection.UsesOnlyCountAndPower))
            {
                // Sets that leave a matching for the ordinary slots form a matroid.
                // Taking the highest power card that preserves a matching maximizes
                // total power at each count, even when the slots share candidates.
                var reserved = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
                return selection.Complete(payer, eligible, prefix.Cast<Card>().ToArray(),
                    slots.Count == 0 ? null : TryReserve) is not null;

                bool TryReserve(Card card)
                {
                    reserved.Add(card);
                    if (Match(slots, candidate => used.Contains(candidate) || reserved.Contains(candidate)) is not null)
                        return true;
                    reserved.Remove(card);
                    return false;
                }
            }

            foreach (var group in selection.Groups(payer, eligible, prefix.Cast<Card>().ToArray()))
            {
                var added = group.Where(card => !prefix.Contains(card)).ToArray();
                used.UnionWith(added);
                if (AssignGroups(index + 1)) return true;
                used.ExceptWith(added);
            }
            return false;
        }

    }

    public static IReadOnlyList<ICard>? Match(IReadOnlyList<IReadOnlyList<ICard>> slots, Func<ICard, bool> unavailable)
    {
        var assigned = new Dictionary<ICard, int>(ReferenceEqualityComparer.Instance);
        var objects = new ICard[slots.Count];
        for (var slot = 0; slot < slots.Count; slot++)
            if (!Assign(slot, new(ReferenceEqualityComparer.Instance))) return null;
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
