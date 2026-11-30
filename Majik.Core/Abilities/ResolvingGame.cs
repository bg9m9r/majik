using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.Abilities;

/// <summary>
/// The services of the game an effect is resolving in. A card's abilities
/// are shared with the bot's simulated copies of the game, so an effect that
/// registers through a service captured when the card was built would
/// register on the live game while a simulation resolves it. An effect reads
/// them here instead: the resolving game's players carry its bus.
/// </summary>
public static class ResolvingGame
{
    /// <summary>The player in the resolving game that <paramref name="player"/> is
    /// (the same seat in a simulated copy), or <paramref name="player"/> itself.</summary>
    public static Player PlayerFor(ResolutionContext ctx, Player player)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(player);
        return ctx.Game?.AllPlayers.FirstOrDefault(p => p.Id == player.Id) ?? player;
    }

    /// <summary>The replacement bus of the game the effect resolves in; null
    /// outside a game (a bare unit test with no bus attached).</summary>
    public static ReplacementBus? Replacements(ResolutionContext ctx) =>
        PlayerFor(ctx, ctx.Controller).Replacements;
}
