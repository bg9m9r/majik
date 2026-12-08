using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.TestSupport;

/// <summary>
/// Mana in a pool as part of a starting position: a test's arrange step puts
/// it there, no object produced it. The engine's own
/// <see cref="Player.AddManaToPool"/> asks every producer for its source and
/// duration (CR 106.3, 500.4); this is the one place that leaves them out.
/// The test projects import it (<c>using static</c>), so
/// <c>player.AddManaToPool(ManaCost.Parse("RR"))</c> in a test means this.
/// </summary>
public static class StartingMana
{
    /// <summary>Mana with no source. Ordinary mana (it empties as the step
    /// ends) unless the test says what it carries.</summary>
    public static IReadOnlyList<ManaUnit> AddManaToPool(
        this Player player, ManaCost mana,
        SpendRestriction? restriction = null, ManaDuration lasts = ManaDuration.Step, ManaRider? rider = null) =>
        player.AddManaToPool(mana, source: default, lasts, restriction, rider);
}
