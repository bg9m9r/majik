using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

/// <summary>
/// #4455 — the one policy for which floating mana pays a cost (CR 106.4, 106.6,
/// 601.2h — the payer chooses). Every payment spends through it
/// (<see cref="Players.Player.PayManaUnderSpendContext"/>). In order:
/// <list type="number">
/// <item>mana whose effect applies to the spell being paid for (Cavern of
/// Souls for its creature type, Arena of Glory's exert mana for a creature);</item>
/// <item>mana with no effect: restricted mana that may pay this goes before
/// flexible mana of any colour, and restricted units before plain ones of the
/// same colour. Unrestricted mana that outlasts the step (Birgi's, firebending)
/// goes after mana that empties as the step ends (CR 500.4);</item>
/// <item>mana whose effect does nothing here (the exert mana for an instant or
/// an ability), only when nothing else can pay.</item>
/// </list>
/// Restricted mana the spend does not permit never pays.
/// </summary>
internal static class ManaUnitSelection
{
    /// <summary>The pool's kinds of unit. <c>null</c> is generic mana that is
    /// not colorless, which is never tracked.</summary>
    private static readonly ManaColor?[] Kinds =
    [
        null, ManaColor.Colorless, ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green,
    ];

    /// <summary>
    /// The pool left after paying <paramref name="cost"/> and the tracked units
    /// spent, or <c>null</c> when the mana <paramref name="spend"/> permits
    /// cannot pay it. Changes nothing.
    /// </summary>
    public static (ManaPool Pool, IReadOnlyList<ManaProvenanceSlot> Spent)? Select(
        ManaPool pool, IReadOnlyList<ManaProvenanceSlot> tracked, ManaCost cost, ManaSpendContext spend)
    {
        var spentOn = spend.Spell?.Card;
        var permitted = tracked.Where(s => s.CanSpendOn(spend)).ToList();
        var wanted = permitted.Where(s => s.AppliesTo(spentOn)).ToList();
        var unwanted = permitted.Where(s => s.OnSpent is not null && !s.AppliesTo(spentOn)).ToList();

        var offered = pool;
        foreach (var slot in tracked.Where(s => !s.CanSpendOn(spend))) offered = Without(offered, slot.Color, 1);
        if (!offered.CanPay(cost)) return null;

        // Hold back what the cost does not need, the least wanted first: mana
        // whose effect would be wasted, then mana that would be kept anyway,
        // then flexible mana, then restricted mana.
        var lasting = permitted.Where(s => s.OnSpent is null && s.Restriction is null && s.DoesNotEmpty).ToList();
        var restricted = permitted.Where(s => s.OnSpent is null && s.Restriction is not null);
        var free = offered;
        foreach (var kind in Kinds) HoldBack(kind, unwanted.Count(s => s.Color == kind));
        foreach (var kind in Kinds) HoldBack(kind, lasting.Count(s => s.Color == kind));
        UseFirst(wanted.Concat(restricted).ToList());
        UseFirst(wanted);

        var rest = free.Pay(cost).NewPool;
        var left = pool;
        var spent = new List<ManaProvenanceSlot>();
        foreach (var kind in Kinds)
        {
            var count = Count(free, kind) - Count(rest, kind);
            if (count <= 0) continue;
            left = Without(left, kind, count);

            var plain = Math.Max(0, Count(offered, kind) - permitted.Count(s => s.Color == kind));
            count -= Take(wanted.Where(s => s.Color == kind), count);
            count -= Take(permitted.Where(s => s.Color == kind && s.OnSpent is null && !lasting.Contains(s)), count);
            count -= Math.Min(plain, count);
            count -= Take(lasting.Where(s => s.Color == kind), count);
            Take(unwanted.Where(s => s.Color == kind), count);
        }
        return (left, spent);

        void UseFirst(IReadOnlyList<ManaProvenanceSlot> first)
        {
            if (first.Count == 0) return;
            foreach (var kind in Kinds) HoldBack(kind, Count(free, kind) - first.Count(s => s.Color == kind));
        }

        void HoldBack(ManaColor? kind, int atMost)
        {
            for (var held = 0; held < atMost && Count(free, kind) > 0; held++)
            {
                var without = Without(free, kind, 1);
                if (!without.CanPay(cost)) return;
                free = without;
            }
        }

        int Take(IEnumerable<ManaProvenanceSlot> slots, int atMost)
        {
            var taken = slots.Take(atMost).ToList();
            spent.AddRange(taken);
            return taken.Count;
        }
    }

    private static int Count(ManaPool pool, ManaColor? kind) => kind switch
    {
        null => pool.Generic - pool.Colorless,
        ManaColor.Colorless => pool.Colorless,
        ManaColor.White => pool.White,
        ManaColor.Blue => pool.Blue,
        ManaColor.Black => pool.Black,
        ManaColor.Red => pool.Red,
        ManaColor.Green => pool.Green,
        _ => 0,
    };

    private static ManaPool Without(ManaPool pool, ManaColor? kind, int count) => kind switch
    {
        null => pool.RemoveColored(generic: count),
        ManaColor.Colorless => pool.RemoveColored(colorless: count),
        ManaColor.White => pool.RemoveColored(white: count),
        ManaColor.Blue => pool.RemoveColored(blue: count),
        ManaColor.Black => pool.RemoveColored(black: count),
        ManaColor.Red => pool.RemoveColored(red: count),
        ManaColor.Green => pool.RemoveColored(green: count),
        _ => pool,
    };
}
