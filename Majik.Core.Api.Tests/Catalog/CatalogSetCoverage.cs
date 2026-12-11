namespace Majik.Core.Api.Tests.Catalog;

/// <summary>Set coverage only. A card with any hold cannot be completed by spending catalog work units.</summary>
internal static class CatalogSetCoverage
{
    internal sealed record Need(string[] Units, int Weight, bool Held);
    internal sealed record Step(string Unit, int Pool, int Target, int Decks);
    internal sealed record Result((int Pool, int Target, int Decks) Initial, List<Step> Steps, int[] DeckCompletedAt)
    {
        internal (int Pool, int Target, int Decks) At(int units)
        {
            if (units == 0 || Steps.Count == 0) return Initial;
            var step = Steps[Math.Min(units, Steps.Count) - 1];
            return (step.Pool, step.Target, step.Decks);
        }
    }

    internal static Result Apply(Need[] cards, int[][] decks, IEnumerable<string> order) => Run(cards, decks, order);

    internal static Result Greedy(Need[] cards, int[][] decks, IEnumerable<string>? prefix = null) => Run(cards, decks, null, prefix);

    private static Result Run(Need[] cards, int[][] decks, IEnumerable<string>? order, IEnumerable<string>? prefix = null)
    {
        var byUnit = cards.SelectMany((need, i) => need.Units.Select(unit => (unit, i)))
            .ToLookup(x => x.unit, x => x.i, StringComparer.Ordinal);
        var byCard = decks.SelectMany((members, i) => members.Select(card => (card, i))).ToLookup(x => x.card, x => x.i);
        var left = cards.Select(c => c.Units.Length + (c.Held ? 1 : 0)).ToArray();
        var deckLeft = decks.Select(d => d.Count(card => left[card] > 0)).ToArray();
        var covered = left.Count(count => count == 0);
        var targets = cards.Where((c, i) => c.Weight > 0 && left[i] == 0).Count();
        var ready = deckLeft.Count(count => count == 0);
        var result = new Result((covered, targets, ready), [], deckLeft.Select(count => count == 0 ? 0 : -1).ToArray());

        void ApplyUnit(string unit)
        {
            foreach (var card in byUnit[unit])
            {
                if (--left[card] != 0) continue;
                covered++;
                if (cards[card].Weight > 0) targets++;
                foreach (var deck in byCard[card])
                {
                    if (--deckLeft[deck] != 0) continue;
                    ready++;
                    result.DeckCompletedAt[deck] = result.Steps.Count + 1;
                }
            }
            result.Steps.Add(new Step(unit, covered, targets, ready));
        }

        if (order is not null)
        {
            foreach (var unit in order) ApplyUnit(unit);
            return result;
        }

        // Increment the priority of a card's remaining units each time its distance to completion shrinks.
        var units = byUnit.Select(g => g.Key).Order(StringComparer.Ordinal).ToArray();
        var ids = units.Select((unit, id) => (unit, id)).ToDictionary(x => x.unit, x => x.id, StringComparer.Ordinal);
        var cardUnits = cards.Select(c => c.Units.Select(u => ids[u]).ToArray()).ToArray();
        var scores = new double[units.Length];
        var queue = new PriorityQueue<int, (double Score, int Id)>();
        var spent = new bool[units.Length];
        foreach (var unit in prefix ?? [])
        {
            spent[ids[unit]] = true;
            ApplyUnit(unit);
        }
        double Gain(int card) => left[card] == 0 ? 0 : cards[card].Weight / ((double)left[card] * (left[card] + 1));
        foreach (var (unit, id) in ids)
        {
            if (spent[id]) continue;
            scores[id] = byUnit[unit].Sum(Gain);
            queue.Enqueue(id, (-scores[id], id));
        }
        while (queue.TryDequeue(out var id, out var old))
        {
            if (spent[id] || old.Score != -scores[id]) continue;
            spent[id] = true;
            var touched = byUnit[units[id]].Select(card => (card, Previous: Gain(card))).ToArray();
            ApplyUnit(units[id]);
            foreach (var (card, previous) in touched)
            {
                var delta = Gain(card) - previous;
                if (delta == 0) continue;
                foreach (var other in cardUnits[card])
                {
                    if (spent[other]) continue;
                    scores[other] += delta;
                    queue.Enqueue(other, (-scores[other], other));
                }
            }
        }
        return result;
    }

    internal sealed record DeckStep(int Deck, int Units, int HeldCards);

    internal static (Result Curve, List<DeckStep> Focused) DeckFirst(Need[] cards, int[][] decks)
    {
        var left = Enumerable.Range(0, decks.Length).ToList();
        var done = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>();
        var focused = new List<DeckStep>();
        var deckUnits = decks.Select(d => d.SelectMany(i => cards[i].Units).Distinct(StringComparer.Ordinal).ToArray()).ToArray();
        var holds = decks.Select(d => d.Count(i => cards[i].Held)).ToArray();
        while (left.Count > 0)
        {
            var next = left.OrderBy(i => holds[i] > 0).ThenBy(i => deckUnits[i].Count(u => !done.Contains(u)))
                .ThenBy(i => holds[i]).ThenBy(i => i).First();
            foreach (var unit in deckUnits[next].Order(StringComparer.Ordinal))
                if (done.Add(unit)) order.Add(unit);
            left.Remove(next);
            focused.Add(new DeckStep(next, order.Count, holds[next]));
        }
        return (Apply(cards, decks, order), focused);
    }
}
