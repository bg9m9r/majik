using Majik.Core.Game;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Heuristic;

/// <summary>
/// Picks which mana sources to tap. v1: names no source,
/// so the engine's ManaPaymentResolver auto-taps basics on the bot's behalf.
/// </summary>
public static class ManaPolicy
{
    public static IReadOnlyList<ICard> Pick(
        GameContext ctx, Player self, int costGenericAmount, int coloredRequired)
        => Array.Empty<ICard>();
}
