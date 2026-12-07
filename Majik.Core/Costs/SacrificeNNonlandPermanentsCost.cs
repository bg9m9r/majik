using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Sacrifice N nonland permanents" — a count-driven activation cost
/// (CR 117 / 701.16). The controller sacrifices exactly
/// <see cref="Count"/> nonland permanents they control. Bolas's Citadel:
/// "{T}, Sacrifice ten nonland permanents: Each opponent loses 10 life."
///
/// Generalizes <see cref="SacrificeFilteredCost"/> (which sacrifices exactly
/// one) to a fixed count. <see cref="CanPay"/> requires the controller to
/// control at least <see cref="Count"/> nonland permanents; <see cref="Pay"/>
/// moves the first <see cref="Count"/> eligible permanents
/// battlefield → owner's graveyard (CR 701.16). v1 picks deterministically
/// (first eligible) — full agent-driven which-permanents prompting is the same
/// deferred MVP the sibling sacrifice-picker costs wait on.
/// </summary>
public sealed class SacrificeNNonlandPermanentsCost : ICost, ISacrificeChoiceCost
{
    /// <summary>The number of nonland permanents to sacrifice.</summary>
    public int Count { get; }

    private readonly IEventBus? _eventBus;

    /// <inheritdoc/>
    public string Description => $"sacrifice {Count} nonland permanents";

    /// <param name="eventBus">Optional event bus — publishes a
    /// <see cref="PermanentSacrificedEvent"/> (CR 701.16a) per sacrifice so
    /// aristocrat payoffs fire. Null preserves the legacy posture.</param>
    public SacrificeNNonlandPermanentsCost(int count, IEventBus? eventBus = null)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count),
                "Sacrifice count must be non-negative.");
        Count = count;
        _eventBus = eventBus;
    }

    private static bool IsEligible(Permanent p) =>
        p.Zone == ZoneType.Battlefield && !CurrentTypes.HasType(p, CardType.Land);

    /// <inheritdoc/>
    public bool CanPay(Player player)
    {
        if (player == null) return false;
        return SacrificeChoice.Controlled(player)
            .OfType<Permanent>()
            .Count(IsEligible) >= Count;
    }

    /// <inheritdoc/>
    public void Pay(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!CanPay(player))
            throw new InvalidOperationException(
                $"Cannot pay {Description}: fewer than {Count} nonland permanents controlled.");

        var toSacrifice = Picks(player);
        Targets = null;

        foreach (var pick in toSacrifice)
        {
            SacrificeCostHelper.Sacrifice(player, pick, _eventBus);
        }
    }

    /// <summary>The permanents the player chose to sacrifice (null until chosen).</summary>
    public IReadOnlyList<Permanent>? Targets { get; private set; }

    /// <summary>CR 601.2h / 602.2b — the player chooses which permanents the
    /// cost sacrifices (asked through the shared sacrifice choice, with Cancel).</summary>
    int ISacrificeChoiceCost.SacrificeCount => Count;

    /// <summary>CR 701.21a — the permanents of the kind the player controls, least valuable first.</summary>
    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null ? Array.Empty<Permanent>() : SacrificeChoice.Eligible(player, IsEligible);

    /// <summary>Stamp the player's choice (CR 601.2h).</summary>
    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        Targets = chosen is { Count: > 0 } ? chosen.ToList() : null;

    /// <summary>The chosen permanents while they are still a legal payment
    /// (CR 400.7); otherwise (nothing asked: a test or an engine-made
    /// activation) the least valuable eligible ones.</summary>
    private List<Permanent> Picks(Player player)
    {
        var eligible = EligiblePermanents(player);
        return Targets is { } chosen && chosen.Count == Count
               && chosen.Distinct(ReferenceEqualityComparer.Instance).Count() == Count
               && chosen.All(c => eligible.Contains(c))
            ? chosen.ToList()
            : eligible.Take(Count).ToList();
    }
}
