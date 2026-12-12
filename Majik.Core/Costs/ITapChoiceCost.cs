using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2h / 602.2b / 701.26a — a cost that taps untapped permanents the
/// player chooses: "Tap two untapped artifacts you control", "Tap another
/// untapped creature you control", crew (CR 702.122a) and saddle
/// (CR 702.171a). The choice is asked before anything is paid
/// (<see cref="TapChoice.ChooseForCostAsync"/>).
/// <para>None of these is the tap symbol, so a creature that has not been
/// under its controller's control since their most recent turn began may be
/// tapped for them (CR 302.6 limits only {T} and {Q}).</para>
/// </summary>
public interface ITapChoiceCost
{
    string Description { get; }

    /// <summary>What the tapped permanents must add up to.</summary>
    TapRequirement Requirement { get; }

    /// <summary>The permanents that could be tapped for this cost now.</summary>
    IReadOnlyList<Permanent> EligibleToTap(Player player);

    /// <summary>Record the player's choice; null forgets an earlier one.</summary>
    void ChooseTapped(IReadOnlyList<Permanent>? chosen);
}

/// <summary>Either exactly <see cref="Count"/> permanents, or any number with
/// total power <see cref="TotalPower"/> or more.</summary>
public sealed record TapRequirement
{
    private TapRequirement(int count, int? totalPower)
    {
        Count = count;
        TotalPower = totalPower;
    }

    public static TapRequirement Exactly(int count) =>
        count > 0 ? new(count, null) : throw new ArgumentOutOfRangeException(nameof(count));

    public static TapRequirement PowerAtLeast(int power) =>
        power >= 0 ? new(0, power) : throw new ArgumentOutOfRangeException(nameof(power));

    public int Count { get; }
    public int? TotalPower { get; }

    /// <summary>Why <paramref name="chosen"/> does not pay, or null when it does.</summary>
    public string? Refusal(IReadOnlyList<Permanent> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        if (chosen.Distinct(ReferenceEqualityComparer.Instance).Count() != chosen.Count)
            return "The same permanent can't be tapped twice.";
        if (TotalPower is not { } needed)
            return chosen.Count == Count ? null : $"Tap exactly {Count}.";
        var power = chosen.Sum(p => p.GetEffectivePower());
        return power >= needed ? null : $"The chosen creatures have total power {power}; {needed} or more is needed.";
    }

    /// <summary>
    /// The fewest permanents from <paramref name="eligible"/> that pay (their
    /// strongest first, for a power total), or null when they cannot.
    /// </summary>
    public IReadOnlyList<Permanent>? Fewest(IReadOnlyList<Permanent> eligible)
    {
        ArgumentNullException.ThrowIfNull(eligible);
        if (TotalPower is not { } needed)
            return eligible.Count >= Count ? eligible.Take(Count).ToList() : null;
        var picked = new List<Permanent>();
        var total = 0;
        foreach (var p in eligible.OrderByDescending(p => p.GetEffectivePower()))
        {
            if (total >= needed) break;
            picked.Add(p);
            total += p.GetEffectivePower();
        }
        return total >= needed ? picked : null;
    }
}

/// <summary>
/// The shared body of the activation costs that tap permanents the player
/// chooses. Pays with the recorded choice when it still pays; otherwise with
/// the fewest eligible permanents (a path that asks nobody: a bot's simulated
/// game).
/// </summary>
public abstract class TapPermanentsCost : ICost, ITapChoiceCost
{
    private IReadOnlyList<Permanent>? _chosen;

    public abstract string Description { get; }
    public abstract TapRequirement Requirement { get; }

    /// <summary>Whether this untapped permanent of the payer's counts.</summary>
    protected abstract bool Matches(Permanent permanent);

    public IReadOnlyList<Permanent> EligibleToTap(Player player) =>
        player == null
            ? Array.Empty<Permanent>()
            : SacrificeChoice.Controlled(player)
                .Where(p => p.Zone == ZoneType.Battlefield && !p.IsTapped && Matches(p))
                .ToList();

    public void ChooseTapped(IReadOnlyList<Permanent>? chosen) => _chosen = chosen?.ToList();

    /// <summary>The recorded choice, if any.</summary>
    protected IReadOnlyList<Permanent>? Chosen => _chosen;

    public bool CanPay(Player player) => player != null && Requirement.Fewest(EligibleToTap(player)) is not null;

    public void Pay(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var eligible = EligibleToTap(player);
        // CR 701.26a / 400.7 — a choice counts only while every permanent in it
        // is still eligible and it still pays; a stale one is ignored.
        var tapped = _chosen is { } c && c.All(eligible.Contains) && Requirement.Refusal(c) is null
            ? c
            : Requirement.Fewest(eligible)
              ?? throw new InvalidOperationException($"Cannot pay {Description}: not enough eligible permanents.");
        _chosen = null;
        using var change = Fx.ChangeTogether(player);
        foreach (var p in tapped) Fx.Tap(p, player, asCost: true);
    }
}

/// <summary>
/// CR 702.122a / 702.171a — "tap any number of other untapped creatures you
/// control with total power N or greater": the cost of crew and saddle.
/// </summary>
public sealed class TapCreaturesWithTotalPowerCost : TapPermanentsCost, IRebindableCost
{
    private readonly Permanent _source;

    public TapCreaturesWithTotalPowerCost(Permanent source, int power)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        Requirement = TapRequirement.PowerAtLeast(power);
    }

    public override TapRequirement Requirement { get; }

    public override string Description =>
        $"tap any number of other untapped creatures you control with total power {Requirement.TotalPower} or more";

    protected override bool Matches(Permanent permanent) =>
        !ReferenceEquals(permanent, _source) && permanent.IsEffectivelyCreature();

    public ICost RebindTo(object oldSource, object newSource) =>
        ReferenceEquals(oldSource, _source) && newSource is Permanent p
            ? new TapCreaturesWithTotalPowerCost(p, Requirement.TotalPower!.Value)
            : this;
}
