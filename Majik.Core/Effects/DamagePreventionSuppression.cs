using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 615.12 — an effect that says damage "can't be prevented". While one
/// covers a damage event, every prevention effect (<see cref="IDamagePrevention"/>,
/// including protection, CR 702.16e) is skipped for it. Replacement effects
/// that are not prevention (doubling, Worship, redirection) still apply.
/// Registered on the game's <see cref="ReplacementBus"/>
/// (<see cref="ReplacementBus.RegisterSuppressor"/>).
/// </summary>
public interface IDamagePreventionSuppressor
{
    /// <summary>Whether damage of <paramref name="intent"/> can't be prevented.</summary>
    bool Suppresses(DamageIntent intent);
}

/// <summary>
/// "Damage can't be prevented this turn." (Skullcrack, Stomp, Wild Slash
/// with ferocious.) Dropped in the cleanup step (CR 514.2).
/// </summary>
public sealed class DamageCantBePreventedThisTurn : IDamagePreventionSuppressor, IEndOfTurnExpirable
{
    public bool Suppresses(DamageIntent intent) => true;
    public bool ExpiresAtEndOfTurn => true;
}

/// <summary>
/// A static "damage can't be prevented" from a permanent, while it is on the
/// battlefield: Sunspine Lynx ("Damage can't be prevented."), Questing Beast
/// ("Combat damage that would be dealt by creatures you control can't be
/// prevented."). <paramref name="covers"/> narrows which damage it covers.
/// </summary>
public sealed class DamageCantBePreventedWhileOnBattlefield(Permanent source, Func<DamageIntent, bool> covers)
    : IDamagePreventionSuppressor
{
    public Permanent Source { get; } = source;

    public bool Suppresses(DamageIntent intent) =>
        Source.Zone == Zones.ZoneType.Battlefield && covers(intent);
}
