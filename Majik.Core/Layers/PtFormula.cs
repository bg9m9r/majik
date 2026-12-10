using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Targeting;

namespace Majik.Core.Layers;

/// <summary>
/// Layer 7 (CR 613.4) — a power and a toughness, each a <see cref="Quantity"/>
/// read from the view under construction; null leaves that one alone ("its base
/// toughness becomes 1"). Layer 7a and 7b set to the values, 7c adds them.
/// </summary>
public sealed record PtFormula(Quantity? Power, Quantity? Toughness)
{
    /// <summary>The numbers <paramref name="power"/>/<paramref name="toughness"/>.</summary>
    public static PtFormula Of(int power, int toughness) => new(Quantity.Of(power), Quantity.Of(toughness));

    /// <summary>"Power and toughness are each equal to …".</summary>
    public static PtFormula Each(Quantity value) => new(value, value);

    /// <summary>What the two quantities read from the rows of the view.</summary>
    internal CharacteristicSet Reads =>
        (Power?.Reads ?? CharacteristicSet.None) | (Toughness?.Reads ?? CharacteristicSet.None);

    internal ObjectCharacteristics Set(ObjectCharacteristics row, in PartContext context) => row with
    {
        Power = Power is null ? row.Power : Power.Evaluate(context.Scope, context.Affected.Ref),
        Toughness = Toughness is null ? row.Toughness : Toughness.Evaluate(context.Scope, context.Affected.Ref),
    };

    internal ObjectCharacteristics Add(ObjectCharacteristics row, in PartContext context) => row with
    {
        Power = Power is null ? row.Power : (row.Power ?? 0) + Power.Evaluate(context.Scope, context.Affected.Ref),
        Toughness = Toughness is null ? row.Toughness : (row.Toughness ?? 0) + Toughness.Evaluate(context.Scope, context.Affected.Ref),
    };
}

/// <summary>
/// A number read from the view under construction: a small expression tree
/// ("the number of card types among cards in all graveyards", "your life
/// total").
/// </summary>
public abstract record Quantity
{
    private protected Quantity() { }

    /// <param name="scope">The view, the effect's source and "you".</param>
    /// <param name="affected">The object the value is for.</param>
    public abstract int Evaluate(EffectScope scope, ObjectRef affected);

    /// <summary>The characteristics the value reads from the rows of the view: with every one
    /// of them the same on every row, the value is the same. An effect of the same sublayer
    /// that changes none of them cannot change it (CR 613.8a).</summary>
    internal abstract CharacteristicSet Reads { get; }

    /// <summary>The number, for a quantity that is one.</summary>
    internal virtual int? Fixed => null;

    /// <summary>The number of <paramref name="kind"/> counters on the source ("for each charge counter on it").</summary>
    public static Quantity CountersOnSource(CounterType kind) => new SourceCounterCount(kind);

    /// <summary>The value of the last band the number of <paramref name="kind"/> counters on the
    /// source is in (a leveler's printed power or toughness, CR 711.2); 0 outside every band.</summary>
    public static Quantity ByCountersOnSource(CounterType kind, IEnumerable<(int Min, int Max, int Value)> bands) =>
        new BandedByCounters(kind, bands.ToImmutableArray());

    public static implicit operator Quantity(int value) => Of(value);

    public static Quantity Of(int value) => new Constant(value);

    /// <summary>The number of objects <paramref name="selector"/> picks out.</summary>
    public static Quantity Count(Selector selector) => new CountOf(RequireViewSelector(selector));

    /// <summary>The number of card types among the objects <paramref name="selector"/> picks out (Tarmogoyf).</summary>
    public static Quantity CardTypesAmong(Selector selector) => new CardTypesOf(RequireViewSelector(selector));

    /// <summary>"Your life total".</summary>
    public static Quantity YourLife { get; } = new LifeOfYou();

    public static Quantity operator +(Quantity a, Quantity b) => new Sum(a, b);

    public static Quantity operator -(Quantity a) => new Negated(a);

    public static Quantity operator -(Quantity a, Quantity b) => new Sum(a, new Negated(b));

    /// <summary>The escape hatch: a static function of the view, the scope's
    /// source and the affected object. Counted; it only falls.</summary>
    public static Quantity Custom(Func<EffectScope, ObjectRef, int> value) =>
        new CustomQuantity(StaticFunction.Require(value, nameof(value)));

    private static CharacteristicSet ReadsOf(Selector selector) =>
        selector is ViewSelector inView ? inView.Reads : CharacteristicSet.All;

    private static Selector RequireViewSelector(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (!selector.ReadsCharacteristicsView)
            throw new ArgumentException(
                "A quantity of a layer part counts in the view under construction (CR 613.6): use a selector that reads it.",
                nameof(selector));
        return selector;
    }

    internal sealed record Constant(int Value) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) => Value;
        internal override int? Fixed => Value;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record CountOf(Selector Selector) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) => Selector.Select(scope).Count;

        internal override CharacteristicSet Reads => ReadsOf(Selector);
    }

    internal sealed record CardTypesOf(Selector Selector) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected)
        {
            var seen = 0;
            foreach (var obj in Selector.Select(scope))
                foreach (var type in scope.View[obj].Types) seen |= 1 << (int)type;
            return System.Numerics.BitOperations.PopCount((uint)seen);
        }

        internal override CharacteristicSet Reads => ReadsOf(Selector) | CharacteristicSet.Types;
    }

    /// <summary>The unspent mana of one type, or of all types.</summary>
    public static Quantity Unspent(ValueObjects.ManaColor? color = null) => new UnspentMana(color);

    internal sealed record UnspentMana(ValueObjects.ManaColor? Color) : Quantity
    {
        internal int Count(ValueObjects.ManaCounts pool) => Color is { } c ? pool[c] : pool.Total;
        public override int Evaluate(EffectScope scope, ObjectRef affected) =>
            Count(scope.View.Board.Find(scope.You)?.Unspent ?? default);
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record LifeOfYou : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) =>
            scope.View.Board.Find(scope.You)?.Life ?? 0;

        /// <summary>A life total is the board's, which no layer changes.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record Sum(Quantity A, Quantity B) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) =>
            A.Evaluate(scope, affected) + B.Evaluate(scope, affected);

        internal override CharacteristicSet Reads => A.Reads | B.Reads;
    }

    internal sealed record Negated(Quantity A) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) => -A.Evaluate(scope, affected);
        internal override CharacteristicSet Reads => A.Reads;
    }

    internal sealed record SourceCounterCount(CounterType Kind) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) =>
            scope.View.Board.Find(scope.Source)?.CountOf(Kind) ?? 0;

        /// <summary>Counters are the board's, which no layer changes.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record BandedByCounters(CounterType Kind, ImmutableArray<(int Min, int Max, int Value)> Bands) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) =>
            At(scope.View.Board.Find(scope.Source)?.CountOf(Kind) ?? 0);

        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal int At(int count)
        {
            var value = 0;
            foreach (var band in Bands)
                if (count >= band.Min && count <= band.Max) value = band.Value;
            return value;
        }

        public bool Equals(BandedByCounters? other) =>
            other is not null && Kind == other.Kind && Bands.SequenceEqual(other.Bands);

        public override int GetHashCode() => HashCode.Combine(Kind, Bands.Length);
    }

    internal sealed record CustomQuantity(Func<EffectScope, ObjectRef, int> Value) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) => Value(scope, affected);

        /// <summary>A function may read anything.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.All;
    }
}
