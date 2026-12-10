using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>The CR 700.2 choices that reached resolution in a real game.</summary>
internal sealed record ModalResolution(string Face, int Seats, int ModeCount, IReadOnlyList<int> Modes);

/// <summary>Records resolutions for the observer attached to the game.</summary>
internal static class ModalResolutionTrace
{
    internal static ModalResolution? Capture(ICard? source, Player controller, int modeCount, IReadOnlyList<int>? modes) =>
        controller.Game is { ObserveModalResolution: not null } game && source is not null && modes is { Count: > 0 }
            ? new(source.Name, game.PlayersAsSetUp.Count, modeCount, modes.ToArray())
            : null;

    internal static void Resolved(Player controller, ModalResolution? resolution)
    {
        if (resolution is not null) controller.Game?.ObserveModalResolution?.Invoke(resolution);
    }
}
