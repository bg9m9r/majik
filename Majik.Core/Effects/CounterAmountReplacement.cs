using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>An event that would put some number of counters on a permanent
/// (<see cref="CounterAddIntent"/>) or a player
/// (<see cref="PlayerCounterAddIntent"/>).</summary>
public interface ICounterPlacementIntent<TSelf> : IReplaceableEvent where TSelf : class
{
    /// <summary>The kind of counter that would be put.</summary>
    CounterType Type { get; }

    /// <summary>How many counters would be put.</summary>
    int Amount { get; }

    /// <summary>The player putting the counters (CR 122.6).</summary>
    Players.Player? PutBy { get; }

    /// <summary>Whether an effect puts the counters (CR 614.16).</summary>
    bool ByEffect { get; }

    /// <summary>The placement after a replacement changes its amount and cause.</summary>
    TSelf WithAmount(int amount, bool byEffect);
}

/// <summary>How counters read, and which the affected player wants.</summary>
internal static class CounterWording
{
    /// <summary>"3 +1/+1 counters".</summary>
    internal static string Counted(int amount, CounterType type) =>
        $"{amount} {type.Name} counter{(amount == 1 ? "" : "s")}";

    /// <summary>The more the better, except for kinds the affected player
    /// wants fewer of.</summary>
    internal static int Preference(CounterType type, int amount) =>
        type == CounterType.MinusOneMinusOne
        || type == CounterType.MinusZeroMinusOne
        || type == CounterType.Stun
        || type == CounterType.Poison
            ? -amount
            : amount;
}

/// <summary>
/// CR 614.1a — what a counter-amount replacement puts "instead", as a function
/// of the number that would have been put. Replacements built from these
/// compose in whatever order the affected player applies them (CR 616.1):
/// each reads the number the one before it left.
/// </summary>
public sealed class CounterAmountChange
{
    private readonly string _words;
    private readonly Func<int, int> _change;

    private CounterAmountChange(string words, Func<int, int> change)
    {
        _words = words;
        _change = change;
    }

    /// <summary>"That many plus one" (Hardened Scales).</summary>
    public static CounterAmountChange PlusOne { get; } = new("that many plus one", n => n + 1);

    /// <summary>"Twice that many" (Doubling Season).</summary>
    public static CounterAmountChange Twice { get; } = new("twice that many", n => n * 2);

    public static CounterAmountChange HalfRoundedDown { get; } = new("half that many, rounded down", n => n / 2);

    /// <summary>"That many minus one" (Vizier of Remedies).</summary>
    public static CounterAmountChange MinusOne { get; } = new("that many minus one", n => n - 1);

    /// <summary>None at all: "can't have counters put on it" (Solemnity).</summary>
    public static CounterAmountChange None { get; } = new("none", _ => 0);

    /// <summary>The number put instead of <paramref name="amount"/>, never
    /// below zero (CR 107.1b). Nothing stays nothing: no counters would be
    /// put, so there is no event to change.</summary>
    public int Apply(int amount) => amount <= 0 ? 0 : Math.Max(0, _change(amount));

    public override string ToString() => _words;
}

/// <summary>
/// The one shape of a counter-amount replacement (#4428): while its source is
/// on the battlefield, a placement of one or more counters that it
/// <see cref="Covers"/> puts <see cref="Change"/> of them instead (CR 614.1a).
/// A card chooses only which placements it covers and how the number changes;
/// it cannot rewrite the event any other way.
/// <para>Once a placement reaches zero nothing further applies to it: "if one
/// or more counters would be put" no longer holds (CR 616.1f).</para>
/// </summary>
public abstract class CounterAmountReplacement<TIntent> : IReplacementEffect<TIntent>, IReplacementSource
    where TIntent : class, ICounterPlacementIntent<TIntent>
{
    private readonly ICard _source;

    protected CounterAmountReplacement(ICard source, CounterAmountChange change)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        Change = change ?? throw new ArgumentNullException(nameof(change));
    }

    ICard? IReplacementSource.Source => _source;

    /// <summary>How the number of counters changes.</summary>
    public CounterAmountChange Change { get; }

    public bool OneShot => false;
    public object? Tag => this;

    /// <summary>"Can't have counters put on it" is a "can't" (CR 614.17).</summary>
    public bool IsProhibition => Change == CounterAmountChange.None;

    public bool Applies(TIntent intent, IReadOnlyList<object> history) =>
        intent.Amount > 0 && _source.Zone == ZoneType.Battlefield && Covers(intent);

    public TIntent? Replace(TIntent intent, IReadOnlyList<object> history) =>
        // CR 614.16, 616.1f: the replacement effect puts the counters in the modified event.
        intent.WithAmount(Change.Apply(intent.Amount), byEffect: true);

    /// <summary>Whether this card's text names the placement: the kind of
    /// counter, and who or what would get it.</summary>
    protected abstract bool Covers(TIntent intent);
}

/// <summary>A <see cref="CounterAmountReplacement{TIntent}"/> whose coverage is
/// given where it is registered.</summary>
public sealed class ConditionalCounterAmountReplacement<TIntent> : CounterAmountReplacement<TIntent>
    where TIntent : class, ICounterPlacementIntent<TIntent>
{
    private readonly Func<TIntent, bool> _covers;

    public ConditionalCounterAmountReplacement(ICard source, CounterAmountChange change, Func<TIntent, bool> covers)
        : base(source, change)
    {
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
    }

    protected override bool Covers(TIntent intent) => _covers(intent);
}

/// <summary>CR 122.6. The two clauses of a replacement that distinguishes
/// who puts counters, for either kind of recipient.</summary>
internal static class CounterPlacementByPlayer
{
    internal static Action Register(Permanent source, ReplacementBus bus, CounterAmountChange own, CounterAmountChange opponents)
    {
        var registered = new List<object>();
        Add<CounterAddIntent>();
        Add<PlayerCounterAddIntent>();
        return () => registered.ForEach(bus.UnregisterAny);

        void Add<T>() where T : class, ICounterPlacementIntent<T>
        {
            var you = new ConditionalCounterAmountReplacement<T>(source, own, i =>
                i.PutBy is { } player && player == source.Controller);
            var others = new ConditionalCounterAmountReplacement<T>(source, opponents, i =>
                i.PutBy is { } player && source.Controller is { } controller && player != controller);
            bus.Register(you);
            bus.Register(others);
            registered.Add(you);
            registered.Add(others);
        }
    }
}
