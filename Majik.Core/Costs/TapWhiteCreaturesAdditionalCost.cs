using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Tap three untapped white creatures you control" (Battle Screech's
/// flashback cost). The player chooses (<see cref="ITapChoiceCost"/>).
/// </summary>
public sealed class TapWhiteCreaturesAdditionalCost : IAdditionalCost, ITapChoiceCost
{
    private IReadOnlyList<Permanent>? _chosen;

    public int Count { get; }

    public TapWhiteCreaturesAdditionalCost(int count = 3)
    {
        if (count <= 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Must tap at least one creature.");
        Count = count;
    }

    public string Description => $"tap {Count} untapped white creatures you control";

    public TapRequirement Requirement => TapRequirement.Exactly(Count);

    public IReadOnlyList<Permanent> EligibleToTap(Player player) =>
        player == null
            ? Array.Empty<Permanent>()
            : SacrificeChoice.Controlled(player)
                .Where(p => p.Zone == ZoneType.Battlefield && !p.IsTapped && p.IsEffectivelyCreature()
                            && CardColors.GetColors(p).Contains(ManaColor.White))
                .ToList();

    public void ChooseTapped(IReadOnlyList<Permanent>? chosen) => _chosen = chosen?.ToList();

    public bool CanPay(Player caster) => EligibleToTap(caster).Count >= Count;

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        var eligible = EligibleToTap(caster);
        // The player's choice when it still pays; otherwise the first eligible.
        var tapped = _chosen is { } c && c.All(eligible.Contains) && Requirement.Refusal(c) is null
            ? c
            : eligible.Take(Count).ToList();
        _chosen = null;
        using (Fx.ChangeTogether(caster))
        {
            foreach (var p in tapped) Fx.Tap(p, caster, asCost: true);
        }
        return true;
    }
}
