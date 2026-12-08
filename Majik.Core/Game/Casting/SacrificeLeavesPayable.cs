using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2h — a spell whose additional cost sacrifices a permanent (Eldritch
/// Evolution) is paid by giving that permanent up, so the mana it could have
/// made is not there to pay the mana cost (an Eldrazi Spawn sacrificed as the
/// cost cannot also be sacrificed for {C}). Payable when some choice of what
/// to sacrifice leaves the mana payable.
/// </summary>
internal static class SacrificeLeavesPayable
{
    /// <summary>The most choices of mana sources tried; past it the answer is
    /// yes (a castable spell is never hidden).</summary>
    private const int Budget = 2000;

    public static bool Of(ManaAvailability mana, ManaCost cost, ManaSpendContext spend, ICard card, Player caster,
        IReadOnlyList<ISacrificeChoiceCost> sacrifices)
    {
        var given = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        var tried = 0;
        return Try(0);

        // Permanents that are not mana sources are given up first (they cost
        // no mana), so only the sources forced into a sacrifice are enumerated.
        bool Try(int i)
        {
            if (i == sacrifices.Count) return mana.CanPayWithAnySource(cost, spend, card, given);
            var sacrifice = sacrifices[i];
            var eligible = sacrifice.EligiblePermanents(caster).Where(p => !given.Contains(p)).ToList();
            // Too few to choose from: the cost itself is unpayable, which its
            // own check reports (601.2b).
            if (eligible.Count < sacrifice.SacrificeCount) return true;
            var free = eligible.Where(p => !mana.IsSource(p)).Take(sacrifice.SacrificeCount).ToList();
            var sources = eligible.Where(mana.IsSource).ToList();
            var need = sacrifice.SacrificeCount - free.Count;
            given.UnionWith(free);
            try
            {
                if (need == 0) return Try(i + 1);
                foreach (var combo in Combinations(sources, need, 0))
                {
                    if (++tried > Budget) return true;
                    given.UnionWith(combo);
                    var pays = Try(i + 1);
                    given.ExceptWith(combo);
                    if (pays) return true;
                }
                return false;
            }
            finally
            {
                given.ExceptWith(free);
            }
        }
    }

    private static IEnumerable<List<Permanent>> Combinations(List<Permanent> items, int k, int start)
    {
        if (k == 0)
        {
            yield return [];
            yield break;
        }
        for (var i = start; i <= items.Count - k; i++)
        {
            foreach (var rest in Combinations(items, k - 1, i + 1))
            {
                rest.Insert(0, items[i]);
                yield return rest;
            }
        }
    }
}
