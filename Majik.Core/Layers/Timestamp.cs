namespace Majik.Core.Layers;

/// <summary>
/// CR 613.7 — when an object, a counter or an effect came to be, as an order:
/// a lower value is earlier. A value with ordering only.
///
/// <para>Only the game's timestamp authority makes one
/// (<c>Majik.Core.Game.TimestampAuthority</c>, structural step 6.3, #4585):
/// the constructor is not public, <see cref="LayerEngine"/> never makes one, and
/// <c>TimestampAuthorityGuardTests</c> holds that no other code of the engine
/// does. The default value is "no stamp": it is earlier than every stamp the
/// authority gives.</para>
/// </summary>
public readonly record struct Timestamp : IComparable<Timestamp>
{
    internal Timestamp(long order) => Order = order;

    /// <summary>The place in the game's one order. Compared, never computed with.</summary>
    public long Order { get; }

    public int CompareTo(Timestamp other) => Order.CompareTo(other.Order);

    /// <summary>The later of two stamps (CR 613.7a: a static ability's effect
    /// has the later of its object's stamp and the stamp of the effect that
    /// gave the object the ability).</summary>
    public static Timestamp Later(Timestamp a, Timestamp b) => a.Order >= b.Order ? a : b;

    public static bool operator <(Timestamp a, Timestamp b) => a.Order < b.Order;
    public static bool operator >(Timestamp a, Timestamp b) => a.Order > b.Order;
    public static bool operator <=(Timestamp a, Timestamp b) => a.Order <= b.Order;
    public static bool operator >=(Timestamp a, Timestamp b) => a.Order >= b.Order;

    public override string ToString() => Order.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
