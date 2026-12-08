using Majik.Core.Cards;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.Costs;

/// <summary>
/// "Sacrifice [two or more] [noun]" as a cost (CR 701.16, 602.2b): the player
/// chooses exactly that many permanents they control that are the noun.
/// </summary>
public sealed class SacrificePermanentsCost : ICost, ISacrificeChoiceCost
{
    private readonly PermanentNoun _noun;
    private IReadOnlyList<Permanent>? _chosen;

    public SacrificePermanentsCost(int count, PermanentNoun noun)
    {
        if (count <= 1) throw new ArgumentOutOfRangeException(nameof(count));
        SacrificeCount = count;
        _noun = noun ?? throw new ArgumentNullException(nameof(noun));
    }

    public int SacrificeCount { get; }

    public string Description => $"sacrifice {SacrificeCount} {_noun.Text}";

    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null ? Array.Empty<Permanent>() : SacrificeChoice.Eligible(player, _noun.Matches);

    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        _chosen = chosen is { Count: > 0 } ? chosen.ToList() : null;

    public bool CanPay(Player player) => EligiblePermanents(player).Count >= SacrificeCount;

    public void Pay(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var eligible = EligiblePermanents(player);
        var picks = _chosen is { } chosen && chosen.Count == SacrificeCount
                && chosen.Distinct(ReferenceEqualityComparer.Instance).Count() == SacrificeCount
                && chosen.All(eligible.Contains)
            ? chosen
            : eligible.Count == SacrificeCount ? eligible : null;
        _chosen = null;
        // CR 601.2h — the player's choice; never the first ones found.
        if (picks is null)
            throw new InvalidPlayerActionException($"Cannot pay {Description}: the permanents were not chosen (CR 601.2h).");
        foreach (var pick in picks.ToList())
            SacrificeCostHelper.Sacrifice(player, pick, null);
    }
}
