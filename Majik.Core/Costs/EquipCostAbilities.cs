using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

// The static abilities that change what an equip ability costs (CR 118.7,
// 702.6). Each is a fact printed on a permanent and read from the board as the
// cost is determined, so it belongs to the game that permanent is in and lasts
// as long as it is there (#3802: they were process-wide registries).

/// <summary>"Equip abilities you activate that target this creature cost {N}
/// less to activate." (Fervent Champion).</summary>
public sealed class EquipCostReductionAbility(int reduction) : IAbility
{
    public int Reduction { get; } = reduction >= 0
        ? reduction
        : throw new ArgumentOutOfRangeException(nameof(reduction));

    /// <summary>The generic mana an equip ability <paramref name="activator"/>
    /// activates targeting <paramref name="target"/> costs less. "You" is the
    /// target's controller (CR 109.5); several reductions add up.</summary>
    public static int For(Permanent target, Player activator) =>
        target.Zone == Zones.ZoneType.Battlefield && ReferenceEquals(target.Controller, activator)
            ? target.Abilities.OfType<EquipCostReductionAbility>().Sum(a => a.Reduction)
            : 0;
}

/// <summary>"As long as you control N or more artifacts, Equipment you control
/// have equip {0}." (Puresteel Paladin).</summary>
public sealed class ZeroEquipCostAbility(int artifactsNeeded) : IAbility
{
    public int ArtifactsNeeded { get; } = artifactsNeeded >= 0
        ? artifactsNeeded
        : throw new ArgumentOutOfRangeException(nameof(artifactsNeeded));

    /// <summary>True when a permanent <paramref name="player"/> controls gives
    /// their Equipment equip {0} now.</summary>
    public static bool ActiveFor(Player player)
    {
        var controlled = player.Zones.Battlefield.GetCards().ToList();
        var abilities = controlled.SelectMany(c => c.Abilities.OfType<ZeroEquipCostAbility>()).ToList();
        if (abilities.Count == 0) return false;
        var artifacts = controlled.Count(c => CurrentTypes.HasType(c, CardType.Artifact));
        return abilities.Any(a => artifacts >= a.ArtifactsNeeded);
    }
}

/// <summary>What the permanents on the battlefield do to an equip cost. Applied
/// by <see cref="EquipActivatedAbility"/> itself, so no Equipment can leave it
/// out.</summary>
internal static class EquipCostModifiers
{
    /// <summary>The total cost of <paramref name="equip"/>, whose own cost is
    /// <paramref name="cost"/> (CR 601.2f, 602.2b). Equip {0} (CR 702.6) wins;
    /// otherwise the chosen target's reductions come off the generic mana
    /// (CR 118.7a). Before a target is chosen there is no reduction.</summary>
    public static ManaCost Apply(Permanent source, EquipActivatedAbility? equip, ManaCost cost)
    {
        if ((source.Controller ?? source.Owner) is not { } controller) return cost;
        if (ZeroEquipCostAbility.ActiveFor(controller)) return ManaCost.Zero;
        if (equip is not { ChosenTargets: [[Permanent target, ..], ..] }) return cost;

        var reduction = EquipCostReductionAbility.For(target, controller);
        return reduction > 0 ? cost.WithGeneric(cost.Generic - reduction) : cost;
    }
}
