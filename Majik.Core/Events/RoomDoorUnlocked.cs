using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Events;

/// <summary>Rule 709.5h–i. This door was unlocked, possibly fully unlocking the Room.</summary>
public sealed class RoomDoorUnlocked(Permanent room, int ordinal, bool fullyUnlocked) : GameEvent
{
    public Permanent Room { get; } = room;
    public int Ordinal { get; } = ordinal;
    public bool FullyUnlocked { get; } = fullyUnlocked;
}

/// <summary>Rule 510.2. One or more creatures of the same controller simultaneously dealt
/// combat damage to the same player, after redirection and prevention.</summary>
public sealed class CreaturesHitPlayer(Player controller, Player damaged) : GameEvent
{
    public Player Controller { get; } = controller;
    public Player Damaged { get; } = damaged;
}
