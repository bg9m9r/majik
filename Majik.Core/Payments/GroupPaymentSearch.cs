using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Rules;

namespace Majik.Core.Payments;

/// <summary>CR 118.3. A name or power condition can couple the slots of a group.
/// Search the remaining multiplicities of distinguishable objects. Tokens which
/// match the same slots and contribute the same names and power share a counter.</summary>
internal sealed class GroupPaymentSearch
{
    private sealed record Row(int Index, ObjectPayment.Part Part, HashSet<ICard> Eligible,
        HashSet<ICard>[] Slots, int? Power, CostNames Names, IReadOnlyList<ICard> Prefix);

    private readonly Row[] _rows;
    private readonly ICard[][] _classes;
    private readonly int[] _left;
    private readonly int[] _power;
    private readonly Dictionary<ICard, int> _classOf = [];
    private readonly HashSet<string> _failed = [];
    private readonly bool _invalid;

    internal GroupPaymentSearch(Player payer, IEnumerable<ObjectPayment.Entry> entries,
        IReadOnlyDictionary<int, ObjectPayment.Nomination>? nominations, Func<ICard, bool> unavailable)
    {
        var rows = new List<Row>();
        var used = new HashSet<ICard>();
        foreach (var entry in entries)
        {
            var part = entry.Part ?? entry.Read(payer).Part!;
            var eligible = part.Eligible.Where(c => !unavailable(c)).ToHashSet();
            var nomination = nominations?.GetValueOrDefault(entry.Index);
            var prefix = nomination?.Objects ?? [];
            if (nomination?.IsCurrent == false || prefix.Any(c => !eligible.Contains(c) || !used.Add(c))) _invalid = true;
            if (nomination?.Complete == true)
            {
                if (!part.Allows(payer, prefix)) _invalid = true;
                continue;
            }
            var slots = part.SlotCandidates?.Select(slot => slot.ToHashSet()).ToArray() ?? [];
            if (prefix.Count > part.Maximum || prefix.Where((card, i) =>
                    slots.Length > 0 && (i >= slots.Length || !slots[i].Contains(card))).Any()) _invalid = true;
            rows.Add(new(entry.Index, part, eligible, slots,
                (part.Cost as ITapChoiceCost)?.Requirement.TotalPower ?? part.Selection?.MinimumPower,
                part.Selection?.NameConstraint ?? CostNames.Unrestricted, prefix));
        }
        _rows = rows.ToArray();
        var tests = rows.SelectMany(row => row.Slots.Prepend(row.Eligible)).ToArray();
        bool power = rows.Any(row => row.Power.HasValue);
        bool names = rows.Any(row => row.Names != CostNames.Unrestricted);
        _classes = rows.SelectMany(row => row.Eligible).Distinct().Where(c => !used.Contains(c))
            .GroupBy(card => (Membership: string.Concat(tests.Select(set => set.Contains(card) ? '1' : '0')),
                Power: power ? PaidObjectView.PowerOf((Card)card) : 0,
                Names: names ? string.Join("\0", Names(card).Order(StringComparer.OrdinalIgnoreCase)) : ""))
            .Select(group => group.ToArray()).ToArray();
        _left = _classes.Select(group => group.Length).ToArray();
        _power = _classes.Select(group => power ? PaidObjectView.PowerOf((Card)group[0]) : 0).ToArray();
        for (int i = 0; i < _classes.Length; ++i)
            foreach (var card in _classes[i]) _classOf[card] = i;
    }

    private static IEnumerable<string> Names(ICard card) =>
        CardNames.Of((Card)card).Select(CardData.CardNameAliases.Resolve);

    internal bool CanFinish() => !_invalid && Solve(0);

    internal IReadOnlyList<ICard> Options(int index, IReadOnlyList<ICard> prefix)
    {
        if (_invalid) return [];
        // Visit all outgoing choices of this decision in one search. Suffixes
        // with the same remaining multiset share a memo entry across choices.
        var current = Array.FindIndex(_rows, row => row.Index == index);
        (_rows[0], _rows[current]) = (_rows[current], _rows[0]);
        var row = _rows[0];
        foreach (var card in prefix)
            if (!_classOf.TryGetValue(card, out var group) || --_left[group] < 0) return [];
        var good = new HashSet<int>();
        var chosen = prefix.ToList();
        Visit(0, chosen, 0, good);
        return row.Part.Eligible.Where(card => !prefix.Contains(card)
            && _classOf.TryGetValue(card, out var group) && good.Contains(group)).ToArray();
    }

    private bool Solve(int index)
    {
        if (index == _rows.Length) return true;
        var key = index + ":" + string.Join(",", _left);
        if (_failed.Contains(key)) return false;
        // The same point of power cannot belong to two sacrifices. This upper
        // bound rejects overcommitted overlapping thresholds before splitting a group.
        long needed = 0;
        for (int i = index; i < _rows.Length; i++)
            if (_rows[i].Power is { } threshold)
                needed += Math.Max(0L, threshold - _rows[i].Prefix.Sum(c => (long)PaidObjectView.PowerOf((Card)c)));
        long possible = 0;
        for (int i = 0; i < _left.Length; i++) possible += (long)_left[i] * Math.Max(0, _power[i]);
        if (possible >= needed && Visit(index, _rows[index].Prefix.ToList(), 0, null)) return true;
        _failed.Add(key);
        return false;
    }

    private bool Visit(int index, List<ICard> chosen, int start, HashSet<int>? options)
    {
        var row = _rows[index];
        if (!ObjectCostSelection.NamesMatch(row.Names, chosen)) return false;
        long power = row.Power.HasValue ? chosen.Sum(card => (long)PaidObjectView.PowerOf((Card)card)) : 0;
        if (options is null && chosen.Count >= row.Part.Count && power >= row.Power.GetValueOrDefault()
            && Solve(index + 1)) return true;
        if (chosen.Count >= row.Part.Maximum) return false;

        long availablePower = power;
        int availableCount = chosen.Count;
        for (int group = start; group < _classes.Length; group++)
        {
            if (_left[group] == 0 || !row.Eligible.Contains(_classes[group][0])) continue;
            availableCount += _left[group];
            if (row.Power.HasValue)
                availablePower += (long)_left[group] * Math.Max(0, _power[group]);
        }
        if (availableCount < row.Part.Count || availablePower < row.Power.GetValueOrDefault()) return false;
        for (int group = start; group < _classes.Length; group++)
        {
            var card = _classes[group][0];
            if (_left[group] == 0 || !row.Eligible.Contains(card)
                || row.Slots.Length > 0 && !row.Slots[chosen.Count].Contains(card)) continue;
            _left[group]--;
            chosen.Add(card);
            var pays = Visit(index, chosen, row.Slots.Length == 0 && options is null ? group : 0, null);
            chosen.RemoveAt(chosen.Count - 1);
            _left[group]++;
            if (!pays) continue;
            if (options is null) return true;
            options.Add(group);
        }
        return false;
    }

}
