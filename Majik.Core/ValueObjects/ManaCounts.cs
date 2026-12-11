namespace Majik.Core.ValueObjects;

/// <summary>
/// How much mana of each type (CR 106.1b): a number per colour and for
/// colorless. A value computed from mana, never the record of it: a pool's
/// counts are read from its units (<see cref="ManaPool.Counts"/>), and the
/// payment search adds the mana its candidate sources would make to them.
/// There is no "generic" count: generic is a kind of cost that any mana pays
/// (CR 107.4b), not a type of mana.
/// </summary>
public readonly record struct ManaCounts(int White, int Blue, int Black, int Red, int Green, int Colorless)
{
    /// <summary>No mana.</summary>
    public static ManaCounts None => default;

    /// <summary>All the mana counted.</summary>
    public int Total => White + Blue + Black + Red + Green + Colorless;

    public bool IsEmpty => Total == 0;

    /// <summary>The count of one type.</summary>
    public int this[ManaColor color] => color switch
    {
        ManaColor.White => White,
        ManaColor.Blue => Blue,
        ManaColor.Black => Black,
        ManaColor.Red => Red,
        ManaColor.Green => Green,
        ManaColor.Colorless => Colorless,
        _ => 0,
    };

    // CR 107.4h — how many of each type's mana came from a snow source: ten
    // bits a type. Snow is no type of mana, so these are part of the counts above.
    private ulong SnowBits { get; init; }

    private const int SnowWidth = 10;
    private const ulong SnowMax = (1UL << SnowWidth) - 1;

    private static int Slot(ManaColor color) => color switch
    {
        ManaColor.White => 0, ManaColor.Blue => 1, ManaColor.Black => 2,
        ManaColor.Red => 3, ManaColor.Green => 4, ManaColor.Colorless => 5,
        _ => -1,
    };

    /// <summary>CR 107.4h — how much of one type's mana is snow mana.</summary>
    public int Snow(ManaColor color) => Slot(color) is var slot and >= 0
        ? (int)((SnowBits >> (slot * SnowWidth)) & SnowMax) : 0;

    /// <summary>CR 107.4h — all the snow mana counted.</summary>
    public int SnowTotal => SnowBits == 0 ? 0
        : Snow(ManaColor.White) + Snow(ManaColor.Blue) + Snow(ManaColor.Black)
            + Snow(ManaColor.Red) + Snow(ManaColor.Green) + Snow(ManaColor.Colorless);

    /// <summary>These counts with <paramref name="count"/> of one type's mana
    /// marked as snow mana, never more than the type has.</summary>
    internal ManaCounts WithSnow(ManaColor color, int count)
    {
        if (Slot(color) is not (var slot and >= 0)) return this;
        var value = (ulong)Math.Clamp(count, 0, Math.Min(this[color], (int)SnowMax));
        return this with { SnowBits = (SnowBits & ~(SnowMax << (slot * SnowWidth))) | (value << (slot * SnowWidth)) };
    }

    // This total of each type, with the snow mana of each given by a rule.
    private ManaCounts WithSnowOf(Func<ManaColor, int> snow)
    {
        var result = this with { SnowBits = 0 };
        foreach (var type in Types) result = result.WithSnow(type, snow(type));
        return result;
    }

    private static readonly ManaColor[] Types =
    [
        ManaColor.Colorless, ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green,
    ];

    /// <summary>The amount <paramref name="produced"/> is, as mana (CR 106.1b):
    /// a number written as generic is colorless mana.</summary>
    /// <param name="snow">A snow source produced it (CR 107.4h).</param>
    public static ManaCounts Of(ManaCost produced, bool snow = false)
    {
        ArgumentNullException.ThrowIfNull(produced);
        var counts = new ManaCounts(produced.White, produced.Blue, produced.Black, produced.Red, produced.Green, produced.Generic);
        return snow ? counts.AllSnow() : counts;
    }

    /// <summary>These counts, all of it snow mana.</summary>
    internal ManaCounts AllSnow()
    {
        var result = this;
        foreach (var type in Types) result = result.WithSnow(type, this[type]);
        return result;
    }

    /// <summary>These counts with <paramref name="produced"/> added.</summary>
    public ManaCounts Add(ManaCost produced) => Add(Of(produced));

    public ManaCounts Add(ManaCounts other)
    {
        var sum = new ManaCounts(
            White + other.White, Blue + other.Blue, Black + other.Black,
            Red + other.Red, Green + other.Green, Colorless + other.Colorless);
        if ((SnowBits | other.SnowBits) == 0) return sum;
        var self = this;
        return sum.WithSnowOf(type => self.Snow(type) + other.Snow(type));
    }

    /// <summary>These counts with one more of each named type.</summary>
    public ManaCounts AddColored(int white = 0, int blue = 0, int black = 0, int red = 0, int green = 0, int colorless = 0)
    {
        if (white < 0 || blue < 0 || black < 0 || red < 0 || green < 0 || colorless < 0)
        {
            throw new ArgumentException("Mana amounts cannot be negative");
        }
        return this with
        {
            White = White + white, Blue = Blue + blue, Black = Black + black,
            Red = Red + red, Green = Green + green, Colorless = Colorless + colorless,
        };
    }

    /// <summary>These counts without the named amounts (clamped at zero). Mana
    /// that is not snow mana leaves first.</summary>
    public ManaCounts RemoveColored(int white = 0, int blue = 0, int black = 0, int red = 0, int green = 0, int colorless = 0)
    {
        if (white < 0 || blue < 0 || black < 0 || red < 0 || green < 0 || colorless < 0)
        {
            throw new ArgumentException("Mana amounts cannot be negative");
        }
        var left = new ManaCounts(
            Math.Max(0, White - white), Math.Max(0, Blue - blue), Math.Max(0, Black - black),
            Math.Max(0, Red - red), Math.Max(0, Green - green), Math.Max(0, Colorless - colorless));
        if (SnowBits == 0) return left;
        var self = this;
        return left.WithSnowOf(self.Snow); // WithSnow keeps it within the total
    }

    /// <summary>These counts without <paramref name="other"/> (clamped at zero).</summary>
    public ManaCounts Remove(ManaCounts other) =>
        RemoveColored(other.White, other.Blue, other.Black, other.Red, other.Green, other.Colorless);

    /// <summary>These counts without <paramref name="count"/> of one type.</summary>
    public ManaCounts Without(ManaColor color, int count) => color switch
    {
        ManaColor.White => RemoveColored(white: count),
        ManaColor.Blue => RemoveColored(blue: count),
        ManaColor.Black => RemoveColored(black: count),
        ManaColor.Red => RemoveColored(red: count),
        ManaColor.Green => RemoveColored(green: count),
        ManaColor.Colorless => RemoveColored(colorless: count),
        _ => this,
    };

    /// <summary>These counts with <paramref name="count"/> more of one type.</summary>
    internal ManaCounts Plus(ManaColor color, int count) => color switch
    {
        ManaColor.White => AddColored(white: count),
        ManaColor.Blue => AddColored(blue: count),
        ManaColor.Black => AddColored(black: count),
        ManaColor.Red => AddColored(red: count),
        ManaColor.Green => AddColored(green: count),
        ManaColor.Colorless => AddColored(colorless: count),
        _ => this,
    };

    /// <summary>These counts without one snow mana of a type.</summary>
    internal ManaCounts WithoutOneSnow(ManaColor color)
    {
        var snow = Snow(color);
        return snow == 0 ? this : WithSnow(color, snow - 1).Without(color, 1);
    }

    /// <summary>CR 107.4h — the snow mana left for {S} symbols once the coloured
    /// and {C} symbols of <paramref name="cost"/> have taken their mana, other
    /// mana first.</summary>
    internal int SnowLeftAfter(ManaCost cost)
    {
        if (SnowBits == 0) return 0;
        var left = 0;
        foreach (var type in Types)
        {
            var snow = Snow(type);
            var needed = type switch
            {
                ManaColor.White => cost.White, ManaColor.Blue => cost.Blue, ManaColor.Black => cost.Black,
                ManaColor.Red => cost.Red, ManaColor.Green => cost.Green, _ => cost.Colorless,
            };
            left += snow - Math.Min(snow, Math.Max(0, needed - (this[type] - snow)));
        }
        return left;
    }

    /// <summary>
    /// Whether this much mana pays <paramref name="cost"/>. CR 107.4e — a
    /// hybrid pip needs one mana of a matching half
    /// (<see cref="ManaCost.HybridResolutions"/>). CR 107.4f — a Phyrexian pip
    /// is paid here with mana of its colour; paying one with life is the
    /// payment's choice, made before (<see cref="ManaCost.PayPhyrexian"/>).
    /// </summary>
    public bool CanPay(ManaCost? cost)
    {
        if (cost is null) return false;
        cost = cost.PayPhyrexian(Array.Empty<ManaColor>());
        foreach (var plain in cost.HybridResolutions())
        {
            if (CanPayPlain(plain)) return true;
        }
        return false;
    }

    /// <summary>
    /// What is left after paying <paramref name="cost"/>, and whether it was
    /// payable (when not, nothing is taken). A hybrid pip is paid the first
    /// way of <see cref="ManaCost.HybridResolutions"/> that is payable.
    /// </summary>
    public (ManaCounts NewPool, bool Success) Pay(ManaCost cost)
    {
        ArgumentNullException.ThrowIfNull(cost);
        cost = cost.PayPhyrexian(Array.Empty<ManaColor>());
        foreach (var plain in cost.HybridResolutions())
        {
            if (CanPayPlain(plain)) return (PayPlain(plain), true);
        }
        return (this, false);
    }

    /// <summary>Whether this pays a cost's plain pips (its hybrid pips are
    /// resolved by the caller; its Phyrexian pips were made coloured pips).</summary>
    private bool CanPayPlain(ManaCost cost)
    {
        // CR 601.2h — each coloured pip needs its own colour.
        if (White < cost.White || Blue < cost.Blue || Black < cost.Black || Red < cost.Red || Green < cost.Green)
        {
            return false;
        }

        // CR 107.4c — a {C} pip is paid only with colorless mana.
        if (Colorless < cost.Colorless)
        {
            return false;
        }

        // CR 107.4h — each {S} needs a snow mana the pips above did not take.
        if (cost.Snow > 0 && SnowLeftAfter(cost) < cost.Snow)
        {
            return false;
        }

        // cost.Generic includes the {C} and {S} pips, so one comparison of
        // totals covers them and the generic part (CR 107.4b: any mana pays generic).
        var coloured = cost.White + cost.Blue + cost.Black + cost.Red + cost.Green;
        return Total >= coloured + cost.Generic;
    }

    /// <summary>Pays a cost with no hybrid pip; the caller checked <see cref="CanPayPlain"/>.
    /// Every symbol but {S} takes mana that is not snow mana first.</summary>
    private ManaCounts PayPlain(ManaCost cost)
    {
        Span<int> total = [Colorless, White, Blue, Black, Red, Green];
        Span<int> snow = [0, 0, 0, 0, 0, 0];
        for (var i = 0; i < total.Length; i++) snow[i] = Snow(Types[i]);
        Span<int> pips = [cost.Colorless, cost.White, cost.Blue, cost.Black, cost.Red, cost.Green]; // CR 107.4c
        for (var i = 0; i < total.Length; i++)
        {
            total[i] -= pips[i];
            snow[i] = Math.Min(snow[i], total[i]);
        }
        // CR 107.4h — {S}: any type of snow mana.
        var wanted = cost.Snow;
        for (var i = 0; i < total.Length; i++)
        {
            var taken = Math.Min(wanted, snow[i]);
            snow[i] -= taken;
            total[i] -= taken;
            wanted -= taken;
        }
        // The generic part: colorless mana first (a colour is worth more than
        // snow), then the colours; of each, snow mana last.
        var generic = cost.PlainGeneric;
        Take(total, snow, 0, snowToo: true);
        for (var i = 1; i < total.Length; i++) Take(total, snow, i, snowToo: false);
        for (var i = 1; i < total.Length; i++) Take(total, snow, i, snowToo: true);
        var left = new ManaCounts(total[1], total[2], total[3], total[4], total[5], total[0]);
        for (var i = 0; i < total.Length; i++) left = left.WithSnow(Types[i], snow[i]);
        return left;

        void Take(Span<int> total, Span<int> snow, int type, bool snowToo)
        {
            var taken = Math.Min(generic, snowToo ? total[type] : total[type] - snow[type]);
            total[type] -= taken;
            snow[type] = Math.Min(snow[type], total[type]);
            generic -= taken;
        }
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Colorless > 0) parts.Add($"{Colorless}C");
        if (White > 0) parts.Add($"{White}W");
        if (Blue > 0) parts.Add($"{Blue}U");
        if (Black > 0) parts.Add($"{Black}B");
        if (Red > 0) parts.Add($"{Red}R");
        if (Green > 0) parts.Add($"{Green}G");
        if (SnowBits != 0) parts.Add($"({SnowTotal} snow)");
        return parts.Count > 0 ? string.Join("", parts) : "Empty";
    }
}
