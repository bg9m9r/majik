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

    /// <summary>The amount <paramref name="produced"/> is, as mana (CR 106.1b):
    /// a number written as generic is colorless mana.</summary>
    public static ManaCounts Of(ManaCost produced)
    {
        ArgumentNullException.ThrowIfNull(produced);
        return new(produced.White, produced.Blue, produced.Black, produced.Red, produced.Green, produced.Generic);
    }

    /// <summary>These counts with <paramref name="produced"/> added.</summary>
    public ManaCounts Add(ManaCost produced) => Add(Of(produced));

    public ManaCounts Add(ManaCounts other) => new(
        White + other.White, Blue + other.Blue, Black + other.Black,
        Red + other.Red, Green + other.Green, Colorless + other.Colorless);

    /// <summary>These counts with one more of each named type.</summary>
    public ManaCounts AddColored(int white = 0, int blue = 0, int black = 0, int red = 0, int green = 0, int colorless = 0)
    {
        if (white < 0 || blue < 0 || black < 0 || red < 0 || green < 0 || colorless < 0)
        {
            throw new ArgumentException("Mana amounts cannot be negative");
        }
        return new(White + white, Blue + blue, Black + black, Red + red, Green + green, Colorless + colorless);
    }

    /// <summary>These counts without the named amounts (clamped at zero).</summary>
    public ManaCounts RemoveColored(int white = 0, int blue = 0, int black = 0, int red = 0, int green = 0, int colorless = 0)
    {
        if (white < 0 || blue < 0 || black < 0 || red < 0 || green < 0 || colorless < 0)
        {
            throw new ArgumentException("Mana amounts cannot be negative");
        }
        return new(
            Math.Max(0, White - white), Math.Max(0, Blue - blue), Math.Max(0, Black - black),
            Math.Max(0, Red - red), Math.Max(0, Green - green), Math.Max(0, Colorless - colorless));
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

        // cost.Generic includes the {C} pips, so one comparison of totals
        // covers them and the generic part (CR 107.4b: any mana pays generic).
        var coloured = cost.White + cost.Blue + cost.Black + cost.Red + cost.Green;
        return Total >= coloured + cost.Generic;
    }

    /// <summary>Pays a cost with no hybrid pip; the caller checked <see cref="CanPayPlain"/>.</summary>
    private ManaCounts PayPlain(ManaCost cost)
    {
        var white = White - cost.White;
        var blue = Blue - cost.Blue;
        var black = Black - cost.Black;
        var red = Red - cost.Red;
        var green = Green - cost.Green;
        var colorless = Colorless - cost.Colorless; // CR 107.4c

        // The generic part: colorless mana first, then each colour in order.
        var generic = cost.Generic - cost.Colorless;
        Take(ref colorless);
        Take(ref white);
        Take(ref blue);
        Take(ref black);
        Take(ref red);
        Take(ref green);
        return new(white, blue, black, red, green, colorless);

        void Take(ref int from)
        {
            var taken = Math.Min(generic, from);
            from -= taken;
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
        return parts.Count > 0 ? string.Join("", parts) : "Empty";
    }
}
