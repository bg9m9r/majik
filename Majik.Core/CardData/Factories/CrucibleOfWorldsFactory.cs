using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Crucible of Worlds (Fifth Dawn, {3}).
///
/// Artifact. Oracle text:
///   "You may play land cards from your graveyard."
///
/// The permission (CR 601.3 / 305.1) is registered with
/// <see cref="ZonePlayPermissions.WhileOnBattlefield"/>: its controller holds
/// it while Crucible is on the battlefield, and the priority offer lists their
/// graveyard lands (<see cref="PlayPermissions.Lands"/>). Playing one uses the
/// normal land drop (CR 305.2). The <see cref="StaticAbility"/> carries the
/// printed text.
/// </summary>
[CardName("Crucible of Worlds")]
public static class CrucibleOfWorldsFactory
{
    public const string CardName = "Crucible of Worlds";
    public const string PrintedManaCost = "{3}";

    public const string StaticDescription =
        "You may play land cards from your graveyard.";

    /// <summary>Build Crucible of Worlds.</summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Artifact(CardName, PrintedManaCost);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        card.AddAbility(new StaticAbility(
            source: card,
            controller: owner,
            description: StaticDescription,
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));

        ZonePlayPermissions.WhileOnBattlefield(card, new ZonePlayPermission
        {
            From = ZoneType.Graveyard,
            Lands = static _ => true,
        });

        return card;
    }
}
