using System.Collections.Immutable;
using Majik.Core.Mana;

namespace Majik.Core.ValueObjects;

/// <summary>
/// A player's mana pool (CR 106.4): the list of the units of mana in it
/// (<see cref="ManaUnit"/>), and nothing else. Every number about the pool is
/// counted from the list when asked; none is stored. Immutable: a change is a
/// new pool, made by <see cref="Players.Player"/> when mana is added
/// (<see cref="Players.Player.AddManaToPool"/>), spent
/// (<see cref="Players.Player.PayManaUnderSpendContext"/>), taken back
/// (CR 732.1) or emptied (CR 500.4).
/// <para>A value with no identity of its own: two games never share a pool,
/// only (until a copy binds its own, <see cref="Players.Player"/>) the units
/// in it.</para>
/// </summary>
public readonly struct ManaPool : IEquatable<ManaPool>
{
    private readonly ImmutableArray<ManaUnit> _units;

    /// <summary>The units, in the order they were added.</summary>
    public ImmutableArray<ManaUnit> Units => _units.IsDefault ? ImmutableArray<ManaUnit>.Empty : _units;

    private ManaPool(ImmutableArray<ManaUnit> units) => _units = units;

    /// <summary>The pool with no mana.</summary>
    public static ManaPool Empty => default;

    /// <summary>A pool of <paramref name="units"/>.</summary>
    public static ManaPool Of(IEnumerable<ManaUnit> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        return new ManaPool(units.ToImmutableArray());
    }

    public int White => Count(ManaColor.White);
    public int Blue => Count(ManaColor.Blue);
    public int Black => Count(ManaColor.Black);
    public int Red => Count(ManaColor.Red);
    public int Green => Count(ManaColor.Green);

    /// <summary>CR 106.1b — the colorless mana: the only mana that pays a {C}
    /// pip (CR 107.4c).</summary>
    public int Colorless => Count(ManaColor.Colorless);

    /// <summary>All the mana in the pool.</summary>
    public int Total => Units.Length;

    public bool IsEmpty => Units.IsEmpty;

    /// <summary>How many units of <paramref name="color"/> the pool holds.</summary>
    public int Count(ManaColor color)
    {
        var n = 0;
        foreach (var unit in Units)
        {
            if (unit.Color == color) n++;
        }
        return n;
    }

    /// <summary>The pool's mana by type, whatever it may be spent on.</summary>
    public ManaCounts Counts => CountOf(Units);

    /// <summary>CR 106.6 — the mana <paramref name="spend"/> may use, by type:
    /// the units whose restriction permits it.</summary>
    public ManaCounts CountsFor(ManaSpendContext spend)
    {
        int w = 0, u = 0, b = 0, r = 0, g = 0, c = 0;
        var snow = false;
        foreach (var unit in Units)
        {
            if (!unit.CanSpendOn(spend)) continue;
            Tally(unit.Color, ref w, ref u, ref b, ref r, ref g, ref c);
            snow |= unit.Snow;
        }
        var counts = new ManaCounts(w, u, b, r, g, c);
        return snow ? WithSnowOf(counts, Units.Where(unit => unit.CanSpendOn(spend))) : counts;
    }

    /// <summary>The mana in <paramref name="units"/> by type.</summary>
    public static ManaCounts CountOf(IEnumerable<ManaUnit> units)
    {
        int w = 0, u = 0, b = 0, r = 0, g = 0, c = 0;
        List<ManaUnit>? snow = null;
        foreach (var unit in units)
        {
            Tally(unit.Color, ref w, ref u, ref b, ref r, ref g, ref c);
            if (unit.Snow) (snow ??= []).Add(unit);
        }
        var counts = new ManaCounts(w, u, b, r, g, c);
        return snow is null ? counts : WithSnowOf(counts, snow);
    }

    // CR 107.4h — marks which of the counted mana is snow mana.
    private static ManaCounts WithSnowOf(ManaCounts counts, IEnumerable<ManaUnit> units)
    {
        foreach (var unit in units)
        {
            if (unit.Snow) counts = counts.WithSnow(unit.Color, counts.Snow(unit.Color) + 1);
        }
        return counts;
    }

    private static void Tally(ManaColor color, ref int w, ref int u, ref int b, ref int r, ref int g, ref int c)
    {
        switch (color)
        {
            case ManaColor.White: w++; break;
            case ManaColor.Blue: u++; break;
            case ManaColor.Black: b++; break;
            case ManaColor.Red: r++; break;
            case ManaColor.Green: g++; break;
            case ManaColor.Colorless: c++; break;
        }
    }

    /// <summary>Whether the pool's mana pays <paramref name="cost"/>, counting
    /// every unit: a cost with a spend (a spell, an ability) asks
    /// <see cref="CountsFor"/> instead, which leaves out the mana that may not
    /// be spent on it.</summary>
    public bool CanPay(ManaCost? cost) => Counts.CanPay(cost);

    /// <summary>This pool with <paramref name="units"/> added.</summary>
    public ManaPool Add(IEnumerable<ManaUnit> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        var added = Units.AddRange(units);
        return added.Length == Units.Length ? this : new ManaPool(added);
    }

    /// <summary>This pool without <paramref name="units"/>: for each, one unit
    /// equal to it leaves (interchangeable units compare equal). A unit the
    /// pool does not hold is skipped.</summary>
    public ManaPool Remove(IEnumerable<ManaUnit> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        var builder = Units.ToBuilder();
        foreach (var unit in units)
        {
            // The newest equal unit leaves, so a mana ability that is reversed
            // takes back what it just added.
            var at = builder.LastIndexOf(unit);
            if (at >= 0) builder.RemoveAt(at);
        }
        return builder.Count == Units.Length ? this : Of(builder);
    }

    /// <summary>This pool with only the units <paramref name="keep"/> accepts.</summary>
    public ManaPool Where(Func<ManaUnit, bool> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);
        var kept = Units.RemoveAll(u => !keep(u));
        return kept.Length == Units.Length ? this : Of(kept);
    }

    /// <summary>The same units in the same order.</summary>
    public bool Equals(ManaPool other) => Units.SequenceEqual(other.Units);

    public override bool Equals(object? obj) => obj is ManaPool other && Equals(other);

    public static bool operator ==(ManaPool left, ManaPool right) => left.Equals(right);

    public static bool operator !=(ManaPool left, ManaPool right) => !left.Equals(right);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var unit in Units) hash.Add(unit);
        return hash.ToHashCode();
    }

    public override string ToString() => Counts.ToString();
}
