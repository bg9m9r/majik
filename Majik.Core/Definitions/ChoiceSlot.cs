namespace Majik.Core.Definitions;

/// <summary>
/// CR 614.12, 607.2d — the kinds of choice a permanent can have made as it
/// entered. One for one with the slots of the permanent object
/// (<c>ChoiceSlots</c>): the setter (<see cref="AsEntersChoiceDef"/>) and the
/// reader (<see cref="LinkDef.Chosen"/>) name the same one.
/// </summary>
public enum ChoiceSlot
{
    CreatureType,
    CardName,
    Color,
    CardType,
    Creature,
    Player,
}
