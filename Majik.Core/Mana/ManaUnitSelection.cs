using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

/// <summary>
/// #4455 — the default choice of which units in a pool pay a cost (CR 106.6,
/// 601.2h — the payer chooses; until a payment names its units, step 7.2, this
/// chooses for them). Every payment spends through it
/// (<see cref="Players.Player.PayManaUnderSpendContext"/>). In order:
/// <list type="number">
/// <item>mana whose rider applies to the spell being paid for (Cavern of
/// Souls for its creature type, Arena of Glory's exert mana for a creature);</item>
/// <item>mana with no rider: restricted mana that may pay this goes before
/// flexible mana of any colour, and restricted units before plain ones of the
/// same colour. Unrestricted mana that outlasts the step (Birgi's, firebending)
/// goes after mana that empties as the step ends (CR 500.4);</item>
/// <item>mana whose rider does nothing here (the exert mana for an instant or
/// an ability), only when nothing else can pay.</item>
/// </list>
/// Restricted mana the spend does not permit never pays.
/// </summary>
internal static class ManaUnitSelection
{
    /// <summary>The types of mana, in the order a generic cost takes them.</summary>
    private static readonly ManaColor[] Types =
    [
        ManaColor.Colorless, ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green,
    ];

    private static readonly (ManaColor Type, bool Snow)[] Classes =
        Types.SelectMany(type => new[] { (type, true), (type, false) }).ToArray();

    /// <summary>How a permitted unit ranks for one spend; the lower is spent first.</summary>
    private enum Rank
    {
        /// <summary>Its rider applies to the spell.</summary>
        Wanted,
        /// <summary>No rider, restricted: it has fewer other uses.</summary>
        Restricted,
        /// <summary>No rider, no restriction, empties with the step.</summary>
        Plain,
        /// <summary>No rider, no restriction, outlasts the step.</summary>
        Lasting,
        /// <summary>Its rider would be wasted here.</summary>
        Unwanted,
    }

    /// <summary>
    /// The units of <paramref name="pool"/> that pay <paramref name="cost"/>
    /// for <paramref name="spend"/>, or <c>null</c> when the mana the spend
    /// permits cannot pay it. Changes nothing.
    /// </summary>
    public static IReadOnlyList<ManaUnit>? Select(ManaPool pool, ManaCost cost, ManaSpendContext spend)
    {
        var spentOn = spend.Spell?.Card;
        var ranked = new List<(ManaUnit Unit, Rank Rank)>(pool.Units.Length);
        foreach (var unit in pool.Units)
        {
            if (unit.CanSpendOn(spend)) ranked.Add((unit, RankOf(unit, spentOn)));
        }

        var offered = ManaPool.CountOf(ranked.Select(r => r.Unit));
        if (!offered.CanPay(cost)) return null;

        // Hold back what the cost does not need, the least wanted first: mana
        // whose rider would be wasted, then mana that would be kept anyway,
        // then flexible mana, then restricted mana. Snow mana and other mana
        // of a type are held back apart (CR 107.4h), snow mana first.
        var free = offered;
        foreach (var (type, snow) in Classes) HoldBack(type, snow, Count(type, snow, Rank.Unwanted));
        foreach (var (type, snow) in Classes) HoldBack(type, snow, Count(type, snow, Rank.Lasting));
        UseFirst((type, snow) => Count(type, snow, Rank.Wanted) + Count(type, snow, Rank.Restricted));
        UseFirst((type, snow) => Count(type, snow, Rank.Wanted));

        var rest = free.Pay(cost).NewPool;
        var spent = new List<ManaUnit>();
        foreach (var type in Types)
        {
            foreach (var snow in new[] { false, true })
            {
                var count = Of(free, type, snow) - Of(rest, type, snow);
                if (count <= 0) continue;
                spent.AddRange(ranked.Where(r => r.Unit.Color == type && r.Unit.Snow == snow)
                    .OrderBy(r => r.Rank).Take(count).Select(r => r.Unit));
            }
        }
        return spent;

        static int Of(ManaCounts counts, ManaColor type, bool snow) =>
            snow ? counts.Snow(type) : counts[type] - counts.Snow(type);

        int Count(ManaColor type, bool snow, Rank rank)
        {
            var n = 0;
            foreach (var r in ranked)
            {
                if (r.Rank == rank && r.Unit.Color == type && r.Unit.Snow == snow) n++;
            }
            return n;
        }

        // Keep only the first-choice units of each type free, as far as the
        // cost can still be paid.
        void UseFirst(Func<ManaColor, bool, int> first)
        {
            if (Classes.Sum(c => first(c.Type, c.Snow)) == 0) return;
            foreach (var (type, snow) in Classes) HoldBack(type, snow, Of(free, type, snow) - first(type, snow));
        }

        void HoldBack(ManaColor type, bool snow, int atMost)
        {
            for (var held = 0; held < atMost && Of(free, type, snow) > 0; held++)
            {
                var without = snow ? free.WithoutOneSnow(type) : free.Without(type, 1);
                if (!without.CanPay(cost)) return;
                free = without;
            }
        }
    }

    // Try the usual selection first. For activation costs the choice may
    // affect a later payment. Enumerate other legal multisets only on demand.
    internal static IEnumerable<IReadOnlyList<ManaUnit>> Payments(ManaPool pool, ManaCost cost, ManaSpendContext spend)
    {
        if (Select(pool, cost, spend) is not { } preferred) yield break;
        yield return preferred;
        var units = pool.Units.Where(u => u.CanSpendOn(spend)).ToArray();
        var picked = new List<ManaUnit>();
        foreach (var plain in cost.HybridResolutions())
        foreach (var payment in Pick(plain, 0))
            yield return payment;

        IEnumerable<IReadOnlyList<ManaUnit>> Pick(ManaCost plain, int start)
        {
            int left = plain.TotalValue - picked.Count;
            if (left == 0)
            {
                if (ManaPool.CountOf(picked).CanPay(plain) && !picked.SequenceEqual(preferred))
                    yield return picked.ToArray();
                yield break;
            }
            var seen = new HashSet<ManaUnit>();
            for (var i = start; i <= units.Length - left; i++)
            {
                if (!seen.Add(units[i])) continue;
                picked.Add(units[i]);
                foreach (var found in Pick(plain, i + 1)) yield return found;
                picked.RemoveAt(picked.Count - 1);
            }
        }
    }

    private static Rank RankOf(ManaUnit unit, Cards.ICard? spentOn)
    {
        if (unit.Rider is not null) return unit.RiderAppliesTo(spentOn) ? Rank.Wanted : Rank.Unwanted;
        if (unit.Restriction is not null) return Rank.Restricted;
        return unit.Lasts == ManaDuration.Step ? Rank.Plain : Rank.Lasting;
    }
}
