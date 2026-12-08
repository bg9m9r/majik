namespace Majik.Core.Layers;

/// <summary>
/// CR 613.7 — when an object or an effect came to be, as an order: a lower
/// value is earlier. A value with ordering only; <see cref="LayerEngine"/> never
/// makes one. Who stamps what (613.7a to 613.7m) is the timestamp authority's
/// (structural step 6.3, #4585); until it lands the legacy adapter passes on the
/// stamps of the game's logical clock.
/// </summary>
public readonly record struct Timestamp(long Order) : IComparable<Timestamp>
{
    public int CompareTo(Timestamp other) => Order.CompareTo(other.Order);

    /// <summary>The later of two stamps (CR 613.7a: a static ability's effect
    /// has the later of its object's stamp and the stamp of the effect that
    /// gave the object the ability).</summary>
    public static Timestamp Later(Timestamp a, Timestamp b) => a.Order >= b.Order ? a : b;

    public static bool operator <(Timestamp a, Timestamp b) => a.Order < b.Order;
    public static bool operator >(Timestamp a, Timestamp b) => a.Order > b.Order;
    public static bool operator <=(Timestamp a, Timestamp b) => a.Order <= b.Order;
    public static bool operator >=(Timestamp a, Timestamp b) => a.Order >= b.Order;
}
