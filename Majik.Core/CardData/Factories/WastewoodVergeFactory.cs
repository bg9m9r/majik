using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Wastewood Verge (Bloomburrow).
///
/// Land. Oracle text:
///   "{T}: Add {G}.
///    {T}: Add {B}. Activate only if you control a Swamp or a Forest."
///
/// </summary>
[CardName("Wastewood Verge")]
public static class WastewoodVergeFactory
{
    /// <summary>
    /// Construct Wastewood Verge owned and controlled by <paramref name="owner"/>.
    /// </summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = new Land("Wastewood Verge");
        land.SetOwner(owner);
        land.SetController(owner);

        land.AddAbility(new ManaAbility(land, owner, ManaCost.Parse("G")));

        land.AddAbility(new ManaAbility(land, owner, ManaCost.Parse("B"), ManaRead.ControlsSubtype(land, CardSubtype.Swamp, CardSubtype.Forest)));

        return land;
    }
}
