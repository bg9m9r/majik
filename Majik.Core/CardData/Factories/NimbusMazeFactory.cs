using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>CR 605.1. The two colored modes require the opposite basic land subtype.</summary>
[CardName("Nimbus Maze")]
public static class NimbusMazeFactory
{
    public const string CardName = "Nimbus Maze";

    /// <summary>
    /// Construct Nimbus Maze owned and controlled by <paramref name="owner"/>.
    /// </summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Plain Land — no subtype, no supertype.
        var land = new Land(CardName);
        land.SetOwner(owner);
        land.SetController(owner);

        land.AddAbility(new ManaAbility(land, owner, ManaCost.Parse("C")));

        land.AddAbility(new ManaAbility(
            source: land,
            controller: owner,
            manaGenerated: ManaCost.Parse("W"),
            canActivateCheck: ManaRead.ControlsSubtype(land, CardSubtype.Island)));

        land.AddAbility(new ManaAbility(
            source: land,
            controller: owner,
            manaGenerated: ManaCost.Parse("U"),
            canActivateCheck: ManaRead.ControlsSubtype(land, CardSubtype.Plains)));

        return land;
    }

    /// <summary>
    /// Does Nimbus Maze's live controller control at least one permanent
    /// with <paramref name="subtype"/>? Reads <see cref="Card.Controller"/>
    /// on every call so control-change effects (Threaten, etc.) re-point
    /// the scan automatically (CR 109.5). Returns false when the
    /// controller is not yet assigned (defensive — Nimbus Maze is wired
    /// with SetController on construction, but a mid-zone-move sample
    /// could otherwise NRE).
    /// </summary>
    public static bool ControllerControlsSubtype(Permanent maze, CardSubtype subtype)
    {
        ArgumentNullException.ThrowIfNull(maze);
        var controller = maze.Controller ?? maze.Owner;
        if (controller is null) return false;

        foreach (var card in controller.Zones.Battlefield.GetCards())
        {
            if (card.HasSubtype(subtype)) return true;
        }
        return false;
    }
}
