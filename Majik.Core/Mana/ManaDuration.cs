namespace Majik.Core.Mana;

/// <summary>
/// CR 500.4, 106.4 — how long a unit of floating mana stays in its pool if it
/// is not spent. Ordered: a unit empties when a boundary at or past its
/// duration is reached (<see cref="Players.Player.EmptyManaPool"/>).
/// </summary>
public enum ManaDuration
{
    /// <summary>Ordinary mana: empties as the step or phase ends.</summary>
    Step,

    /// <summary>"This mana lasts until end of combat" (firebending): empties as
    /// the combat phase ends.</summary>
    Combat,

    /// <summary>"Until end of turn, you don't lose this mana as steps and
    /// phases end" (Karn, Legacy Reforged; Birgi): empties as the turn ends.</summary>
    Turn,
}
